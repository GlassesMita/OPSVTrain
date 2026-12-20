"""音频监督使用的可微分声码器，对应 OpenSV.CSharp 的 Vocoder、Excitation 和 Residual。

decode 将声学模型输出与外部基频合成 [T, 72]。Vocoder 分别生成周期激励、
噪声残差和调幅激励，三路独立滤波后相加，输出 T * hop 个单声道采样点。
训练时冻结声码器参数，但保留波形损失到声学特征的梯度路径。
"""

import math
import struct
from functools import lru_cache

import numpy as np
import torch
from torch import nn
from torch.nn import functional as F

from .format import tensor
from .network import Network


class Normalizer(nn.Module):
    def __init__(self, node):
        super().__init__()
        if node.type != "cmpu0" or len(node.children) != 3:
            raise ValueError("Unsupported normalizer")
        for name, child in zip(("lower", "upper", "target"), node.children):
            self.register_buffer(name, torch.from_numpy(tensor(child)))

    def forward(self, x, inverse=False, clamp=False):
        width = self.target[1] - self.target[0]
        if inverse:
            return self.lower + (self.upper - self.lower) * (x - self.target[0]) / width
        y = self.target[0] + width * (x - self.lower) / (self.upper - self.lower).clamp_min(1e-5)
        return y.clamp(self.target[0], self.target[1]) if clamp else y


def decode(normalizer, features, log_f0):
    """还原 [T, 71] 声学特征，在清浊标志后插入 [T, 1] 的基频（自然对数转 Hz）。

    其余列按 1 个辅助量、64 个频谱量、5 个辅助量排列。清浊判定使用硬阈值，
    该列无法从波形损失获得梯度。连续量超出 clamp 范围时梯度也会被截断。
    """
    x = normalizer(features, inverse=True)
    return torch.cat(((x[:, :1] > .5).to(x.dtype), log_f0.exp(),
                      x[:, 1:2].clamp(.01, 3), x[:, 2:66], x[:, 66:].clamp(0, 1)), 1)


@lru_cache(maxsize=1)
def knots():
    """预计算 Liljencrants–Fant 声门脉冲参数表，以一个基频周期为时间单位。

    256 行按形状参数 Rd 从 0.01 到 6 等比取样。每行依次存 Rd、闭合时刻、
    峰值时刻、回落时间参数 Ra，以及 ln(衰减率 / 0.005) 和 ln(增长率 / 0.005)。
    """
    values = []
    for i in range(256):
        rd = .01 * 600 ** (i / 255)
        ra = 1e-6 if rd < .21 else (4.8 * rd - 1) / 100 if rd < 2.7 else .323 / rd
        # 与推理端 MakeKnot 一致，从表中下标 209（Rd 约 1.89）起换用另一组拟合公式。
        if i < 209:
            rk = (22.4 + 11.8 * rd) / 100
            rg = .25 * rk / (.11 * rd / (.5 + 1.2 * rk) - ra)
        else:
            oq = 1 - 1 / (2.17 * rd)
            rg = .0093552 + 5.96 / (7.92 - 2 * oq)
            rk = 2 * rg * oq - .9572
        peak = .5 / rg
        closing = peak * (1 + rk)
        tail = 1 - closing
        # 先二分求回落段衰减率 d，使 (1 - exp(-tail*d)) / d = Ra。
        # 再用回落段面积约束开启段的增长率 g，使一周期内声门流量导数的积分为零。
        lo, hi = 0, 1 / ra
        for _ in range(80):
            d = (lo + hi) / 2
            if -math.expm1(-tail * d) / d > ra:
                lo = d
            else:
                hi = d
        decay = (lo + hi) / 2
        area = (-math.expm1(-tail * decay) - tail * decay * math.exp(-tail * decay)) / (decay ** 2 * ra)
        w = math.pi / peak
        s, c = math.sin(w * closing), math.cos(w * closing)
        def residual(g):
            return area * s * (g * g + w * w) + g * s - w * c + w * math.exp(-g * closing)
        lo, hi = 0, 1
        while residual(hi) > 0:
            hi *= 2
        for _ in range(80):
            g = (lo + hi) / 2
            if residual(g) > 0:
                lo = g
            else:
                hi = g
        values.append((rd, closing, peak, ra, math.log(decay / .005), math.log((lo + hi) / .01)))
    return torch.tensor(values, dtype=torch.float32)


def lf_parameters(shape):
    """按每帧 Rd 查表，返回 [T, 5]。选区间是离散操作，区间内的权重 t 对 Rd 可导。

    前三项线性插值，两个速率在对数域插值后再恢复原尺度。
    """
    table = knots().to(shape.device)
    upper = torch.searchsorted(table[:, 0].contiguous(), shape.contiguous(), right=True)
    left, right = table[(upper - 1).clamp(0, 255)], table[upper.clamp(0, 255)]
    t = ((shape.double() - left[:, 0].double()) /
         (right[:, 0] - left[:, 0]).double().clamp_min(1e-20))[:, None]
    p = left[:, 1:].double() * (1 - t) + right[:, 1:].double() * t
    return torch.cat((p[:, :3], p[:, 3:].exp() * .005), 1)


def lf_spectrum(p, harmonic):
    """合并开启段和回落段的复频谱，得到 [帧数, 谐波数]。harmonic 从 1 起，不含直流。"""
    closing, peak, ra, decay, growth = (v[:, None] for v in p.unbind(1))
    w = 2 * math.pi * harmonic
    sw = math.pi / peak
    angle = sw * closing
    sine = angle.sin()
    s = growth - 1j * w
    rotation = torch.exp(-1j * w * closing)
    opening = -(rotation * (s * sine - sw * angle.cos()) + sw * (-growth * closing).exp()) / (sine * (s * s - sw * sw))
    rate = decay + 1j * w
    endpoint = 1 - decay * ra
    extra = rotation * endpoint * (1 - torch.exp(-1j * w * (1 - closing))) / (1j * w * ra * rate)
    return opening - rotation / rate + torch.where(decay * endpoint >= .005, extra, 0)


def overlap(signal, hop, offset, length):
    """将第 f 帧的第 offset 个采样点（从 0 计）对齐到 f * hop，重叠处累加，越界处舍弃。"""
    indices = torch.arange(signal.shape[0], device=signal.device)[:, None] * hop
    indices = indices + torch.arange(signal.shape[1], device=signal.device) - offset
    valid = (indices >= 0) & (indices < length)
    return signal.new_zeros(length).scatter_add(0, indices[valid], signal[valid])


def excitation(shape, f0, voiced, hop, period, gain):
    """按帧合成谐波，返回周期激励波形和每帧累计的基频周期数。

    period 是每帧的秒数，hop 是每帧的采样点数。每帧生成长 2 * hop 的 Hann 窗，
    窗中心对准 f * hop。清音帧的激励乘零，相位仍按该帧的正基频推进。
    """
    width = 2 * hop
    # 两个长 width 的序列做线性卷积至少需要 2 * width - 1 个点，向上取 2 的幂。
    n = 1 << (2 * width - 2).bit_length()
    rate = np.float32(hop) / np.float32(period)
    increment = (f0 * period).double()
    phases = increment.cumsum(0)
    # 只保留不超过奈奎斯特频率的谐波。h 从 1 开始，频谱第 0 列是基频，
    # 用它校准相位，第 1 列（二次谐波）的模用于幅度归一化。
    count = (.5 * float(rate) / f0).long().clamp(max=width)
    p = lf_parameters(shape)
    h = torch.arange(1, width, device=f0.device, dtype=torch.float64)
    spectrum = lf_spectrum(p, h)
    reference = spectrum[:, 0].angle()
    scale = .1 * float(rate) / (f0.double() * count.clamp_min(1).double() * spectrum[:, 1].abs())
    # phases 已含本帧增量，对应窗中心。回退一帧得到窗左端的相位（弧度）。
    phase = 2 * math.pi * (phases.remainder(1) - increment)
    i = torch.arange(width, device=f0.device, dtype=torch.float64)
    # 谐波 h 在采样点 i 的相位含有乘积 h*i。利用 2hi = h² + i² - (i-h)²
    # 将逐点谐波求和改写为啁啾卷积，即使 F0 不落在 FFT 频点上也能合成。
    chirp = torch.exp(1j * math.pi * f0.double()[:, None] / float(rate) * i.square())
    a = spectrum * torch.exp(1j * h * (phase - reference)[:, None]) * chirp[:, 1:]
    a = a * (h <= count[:, None])
    a = F.pad(a.to(torch.complex64), (1, n - width))
    b = F.pad(chirp.conj().to(torch.complex64), (0, n - width))
    # 负序列仅保留参与卷积的谐波范围。
    tail = (chirp[:, 1:].conj() * (h <= count[:, None])).flip(1).to(torch.complex64)
    b = b + F.pad(tail, (n - width + 1, 0))
    signal = (torch.fft.ifft(torch.fft.fft(a) * torch.fft.fft(b))[:, :width].to(torch.complex128) * chirp).real
    window = gain * (.5 - .5 * torch.cos(2 * math.pi * i / width))
    source = overlap((signal * (scale * voiced)[:, None] * window).float(), hop, hop, len(f0) * hop)
    return source, phases


@lru_cache(maxsize=16)
def gaussian_noise(frames, bands):
    """复现 Residual.Noise 从种子 1 开始的子带噪声，与声学网络的四维噪声相互独立。

    极坐标法每次产生两个高斯样本，按帧逐子带依次使用。保留 float32 中间值和
    配对顺序，以便与推理端逐样本核对。
    """
    state, spare = 1, None
    result = []
    f = np.float32
    def uniform():
        nonlocal state
        state = state * 48271 % 2147483647
        return f(f(state - 1) * f(1 / 1073741824) - f(1))
    for _ in range(frames * bands):
        if spare is not None:
            result.append(spare)
            spare = None
            continue
        while True:
            a, b = uniform(), uniform()
            radius = f(a * a + b * b)
            if 0 < radius <= 1:
                break
        scale = f(np.sqrt(f(f(-2) * np.log(radius) / radius)))
        result.append(f(a * scale))
        spare = f(b * scale)
    return torch.tensor(np.asarray(result).reshape(frames, bands))


class Vocoder(nn.Module):
    def __init__(self, root):
        super().__init__()
        c = root.children
        if len(c) != 13 or len(root.payload) != 18 or root.payload[12] != 1:
            raise ValueError("Unsupported vocoder")
        config = c[0]
        if ((config.type, len(config.payload)) not in (("_vocfv1", 48), ("_vocfv2", 52))
                or struct.unpack_from("<I", config.payload)[0] != 72):
            raise ValueError("Unsupported vocoder configuration")
        self.sample_rate, self.period = struct.unpack_from("<If", config.payload, 8)
        if self.sample_rate <= 0 or not math.isfinite(self.period) or self.period <= 0:
            raise ValueError("Invalid vocoder timing")
        self.hop = round(self.sample_rate * self.period)
        if not 8 <= self.hop <= 65536:
            raise ValueError("Invalid vocoder hop")
        self.force_voiced = len(config.payload) == 52 and struct.unpack_from("<I", config.payload, 48)[0] != 0
        self.gain = float(np.exp(np.float32(struct.unpack_from("<f", root.payload, 4)[0])))
        self.bias = struct.unpack_from("<f", root.payload, 14)[0]
        self.gate = bool(root.payload[13])
        self.normalizer = Normalizer(config.children[0])
        self.shape = Network(c[1])
        self.condition = Network(c[2])
        self.modulation = Network(c[5])
        self.residual = Network(c[11])
        self.projection = Network(c[12])
        if any(len(node.payload) != 13 or struct.unpack_from("<I", node.payload)[0] != 2 for node in c[6:9]):
            raise ValueError("Unsupported spectral filter")
        if len(c[3].children) != 1 or len(c[3].payload) < 8:
            raise ValueError("Invalid spectral heads")
        streams, count = struct.unpack_from("<II", c[3].payload)
        if streams != 3 or not count or len(c[3].payload) != 8 + 16 * count or len(c[3].children[0].children) != count:
            raise ValueError("Invalid spectral head dimensions")
        self.heads = nn.ModuleList(Network(node) for node in c[3].children[0].children)
        self.bands = [struct.unpack_from("<IIII", c[3].payload, 8 + 16 * i) for i in range(len(self.heads))]
        self.bins = max(b[1] for b in self.bands)
        for first, end, fade_in, fade_out in self.bands:
            if not 0 <= first < end <= 65536 or 1 in (fade_in, fade_out) or fade_in + fade_out > end - first:
                raise ValueError("Invalid spectral band")
        if self.bins < 4 or self.bins % 2 or self.bins > 1 << (4 * self.hop - 2).bit_length():
            raise ValueError("Invalid spectrum width")
        for name, value in (("ratios", tensor(c[4])),
                            ("synthesis", np.stack([tensor(node) for node in c[9].children])),
                            ("analysis", np.stack([tensor(node) for node in c[10].children]))):
            self.register_buffer(name, torch.from_numpy(value))
        if (self.analysis.ndim != 2 or self.synthesis.ndim != 2
                or len(self.analysis) != len(self.synthesis) or len(self.analysis) < 2
                or self.hop % len(self.analysis) or self.analysis.shape[1] % 2 != 1
                or self.synthesis.shape[1] % 2 != 1):
            raise ValueError("Invalid subband filters")
        self.requires_grad_(False)

    def noise(self, x, source):
        """在子带上预测残差，再用合成滤波器组还原成与 source 等长的波形。

        每隔 bands 个采样点做一次分析，每个声学帧对应 factor = hop / bands
        个子带时间步。网络在每步接收 bands 路激励分析值和同样多的高斯噪声。
        """
        bands, width = self.analysis.shape
        factor = self.hop // bands
        frames = len(x) * factor
        # first 决定降采样从哪一点开始，bands // 2 - 1 是推理端跳过的起始步数。
        # 此处索引先定位分析窗的右端，再回退 width - 1 取得整窗，越界补零。
        first = bands - 1 - (width // 2) % bands
        indices = first + (torch.arange(frames, device=x.device)[:, None] + bands // 2 - 1) * bands
        indices = indices - (width - 1) + torch.arange(width, device=x.device)
        signals = source[indices.clamp(0, len(source) - 1)] * ((indices >= 0) & (indices < len(source)))
        noise = gaussian_noise(frames, bands).to(x.device)
        inputs = torch.cat((signals @ self.analysis.T, noise), 1)
        # 将每组 factor 步的中心对齐到一个声学帧。偶数步的中心落在两步之间，
        # 需补半步再做线性插值。超出首尾的条件取最近帧的值。
        positions = (torch.arange(frames, device=x.device) - factor // 2 + (.5 if factor % 2 == 0 else 0)) / factor
        left = positions.floor().long()
        mix = (positions - left)[:, None]
        condition = x[left.clamp(0, len(x) - 1)] * (1 - mix) + x[(left + 1).clamp(0, len(x) - 1)] * mix
        y = self.projection(self.residual(inputs, condition))
        # 门控模式预测每个子带通过的噪声比例，关闭门控时直接使用网络预测的幅度。
        if self.gate:
            y = noise * y.sigmoid()
        filtered = y @ self.synthesis
        # 延迟补偿将每个合成窗的负起点移到 0。开头若干窗都从第 0 个样本累加，
        # 与 overlap 按采样点丢弃负索引的边界处理不同。
        latency = (self.synthesis.shape[1] - 1) // 2
        indices = (torch.arange(frames, device=x.device) * bands - latency).clamp_min(0)[:, None]
        indices = indices + torch.arange(self.synthesis.shape[1], device=x.device)
        valid = indices < len(source)
        return source.new_zeros(len(source)).scatter_add(0, indices[valid], filtered[valid])

    def filter(self, values, source):
        """用每帧预测的倒谱系数构造复频率响应，对一路激励做时变滤波。"""
        n = 1 << (4 * self.hop - 2).bit_length()
        half = values.shape[1] // 2
        # 倒谱按 10 / (1 + |阶数|) 缩放，零阶与正阶放在开头，负阶放在末尾。
        # 中间补零后做 FFT 得到复对数响应，取复指数一起恢复幅度和相位。
        first = 10 * values[:, :half + 1] / torch.arange(1, half + 2, device=values.device)
        last = 10 * values[:, half + 1:] / torch.arange(half, 1, -1, device=values.device)
        cepstrum = torch.cat((first, values.new_zeros(len(values), n - 2 * half), last), 1)
        response = torch.fft.rfft(cepstrum).exp()
        indices = torch.arange(len(values), device=values.device)[:, None] * self.hop
        indices = indices + torch.arange(2 * self.hop, device=values.device) - self.hop
        window = torch.hann_window(2 * self.hop, device=values.device)
        signal = source[indices.clamp(0, len(source) - 1)] * ((indices >= 0) & (indices < len(source))) * window
        signal = F.pad(signal, ((n - 2 * self.hop) // 2,) * 2)
        filtered = torch.fft.irfft(torch.fft.rfft(signal) * response, n=n)
        # 输入的 Hann 窗宽为 2 * hop，滤波后保留全部 n 点，只在两端各渐变 16 点。
        # 叠加时中心偏移随补零变为 n // 2。
        edge = values.new_ones(n)
        edge[:16] = torch.arange(1, 17, device=values.device) / 16
        edge[-16:] = torch.arange(15, -1, -1, device=values.device) / 16
        return overlap(filtered * edge, self.hop, n // 2, len(source))

    def forward(self, inputs):
        """将 [T, 72] 解码特征合成为波形。清音帧也要有正基频，供取对数和累计相位。"""
        if inputs.ndim != 2 or inputs.shape[1] != 72 or not 0 < len(inputs) <= 32768:
            raise ValueError("Invalid vocoder input shape")
        if not bool(inputs.isfinite().all()) or not bool((inputs[:, 1] > 0).all()):
            raise ValueError("Invalid vocoder input values")
        voiced = torch.ones_like(inputs[:, 0]) if self.force_voiced else (inputs[:, 0] >= .5).float()
        f0 = inputs[:, 1]
        x = self.normalizer(torch.cat((voiced[:, None], f0.log()[:, None], inputs[:, 2:]), 1), clamp=True)
        shape = 2.9 * self.shape(x).sigmoid()[:, 0] + .1
        condition = self.condition(x)
        # 每个预测头输出三路各 [first, end) 的系数。重叠区按各自的淡入淡出
        # 权重相加，三路的顺序必须与末尾送入 filter 的三种激励一致。
        spectra = x.new_zeros(len(x), 3, self.bins)
        for network, (first, end, fade_in, fade_out) in zip(self.heads, self.bands):
            width = end - first
            weights = x.new_ones(width)
            if fade_in:
                weights[:fade_in] = torch.arange(fade_in, device=x.device) / (fade_in - 1)
            if fade_out:
                weights[-fade_out:] = torch.arange(fade_out - 1, -1, -1, device=x.device) / (fade_out - 1)
            spectra = spectra + F.pad(network(condition).reshape(len(x), 3, width) * weights, (first, self.bins - end))
        source, phases = excitation(shape, f0, voiced, self.hop, self.period, self.gain)
        # 每个调制频率为 F0 * ratio。参数前半为对数幅度，后半为相位偏移（弧度）。
        # 与推理端一致，先将累计周期数舍入到 float32，再按窗中心向两侧推算相位。
        parameters = self.modulation(condition).double()
        ratios = self.ratios.double()
        count = len(ratios)
        angular = 2 * math.pi * ratios
        phase = phases.float().double()[:, None] * angular + parameters[:, count:]
        i = torch.arange(2 * self.hop, device=x.device, dtype=torch.float64)
        step = angular * f0.double()[:, None] * self.period / self.hop
        signal = (parameters[:, :count].exp()[:, :, None] * (phase[:, :, None] + (i - self.hop) * step[:, :, None]).cos()).sum(1)
        window = .5 - .5 * (2 * math.pi * i / (2 * self.hop)).cos()
        modulated = source * (overlap((signal * window).float(), self.hop, self.hop, len(source)) + self.bias)
        residual = self.noise(x, source)
        return sum(self.filter(spectra[:, i], signal) for i, signal in enumerate((source, residual, modulated)))


def spectral_loss(audio, target):
    """对三个窗长等权平均。相对谱误差衡量整体幅度拟合，对数幅度差兼顾较弱的频谱成分。"""
    losses = []
    for size in (256, 512, 1024):
        window = torch.hann_window(size, device=audio.device)
        def magnitude(x):
            return torch.stft(x, size, size // 4, window=window, return_complex=True, pad_mode="constant").abs().clamp_min(1e-5)
        actual, expected = magnitude(audio), magnitude(target)
        losses.append((actual - expected).norm() / expected.norm().clamp_min(1e-5)
                      + (actual.log() - expected.log()).abs().mean())
    return torch.stack(losses).mean()


@lru_cache(maxsize=8)
def _mel_weights(rate, size, count, low, high):
    mel = lambda hz: 2595 * np.log10(1 + hz / 700)
    edges = 700 * (10 ** (np.linspace(mel(low), mel(high), count + 2) / 2595) - 1)
    freqs = np.arange(size // 2 + 1) * rate / size
    weights = np.zeros((count, len(freqs)), np.float32)
    for i in range(count):
        a, b, c = edges[i:i + 3]
        weights[i] = np.clip(np.minimum((freqs - a) / (b - a), (c - freqs) / (c - b)), 0, None)
    return torch.from_numpy(weights)


def mel_bank(rate, size, count, low=40.0, high=16000.0, device="cpu"):
    return _mel_weights(rate, size, count, low, high).to(device)


def mel_spectral_loss(audio, target, rate=48000, floor_db=-60.0):
    """对数距离在 40 Hz 至 16 kHz 的 Mel 频带上计算，谱收敛项仍使用线性频率。

    在 48 kHz 采样率下，线性频点约有三分之二高于 8 kHz。Mel 投影让低频获得
    更细的分辨率。以目标片段的 Mel 幅度峰值为基准，将 floor_db 按幅度比换算
    后加到两侧，再取对数，减小微弱成分的影响。两组窗长分别平均后相加。
    """
    def magnitude(x, size):
        window = torch.hann_window(size, device=x.device)
        return torch.stft(x, size, size // 4, window=window, return_complex=True, pad_mode="constant").abs().clamp_min(1e-7)
    distance = 0
    for size, count in ((1024, 80), (2048, 128)):
        bank = mel_bank(rate, size, count, device=audio.device)
        actual, expected = bank @ magnitude(audio, size), bank @ magnitude(target, size)
        floor = expected.detach().amax() * 10 ** (floor_db / 20)
        distance = distance + (torch.log(actual + floor) - torch.log(expected + floor)).abs().mean()
    convergence = 0
    for size in (256, 512, 1024):
        actual, expected = magnitude(audio, size), magnitude(target, size)
        convergence = convergence + (actual - expected).norm() / expected.norm().clamp_min(1e-5)
    return distance / 2 + convergence / 3
