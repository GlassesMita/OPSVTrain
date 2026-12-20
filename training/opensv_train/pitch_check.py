"""按音符比较干声与谱面，只提供诊断，不移动音符或修改训练特征。"""
import numpy as np
import parselmouth


def compare_notes(times, hz, intervals, offset):
    """用原始有声帧计算每个音符的中位偏差，正数表示干声高于谱面。"""
    shifts = []
    for start, end, midi in intervals:
        # 谱面时间加 offset 才是录音时间。略去起止各 20 ms，减少换音和辅音影响。
        left, right = np.searchsorted(times, [start + offset + .02, end + offset - .02])
        samples = hz[left:right]
        voiced = samples[samples > 0]
        if len(voiced) >= 5:
            shifts.append(float(69 + 12 * np.log2(np.median(voiced) / 440.) - midi))
    if not shifts:
        return None

    # 每个音符一票，避免一个长音压过所有短音。单一异常帧或一个滑音不判作八度错位。
    shifts = np.asarray(shifts)
    median = float(np.median(shifts))
    same_direction = np.mean(np.sign(median) * shifts >= 6)
    octave = len(shifts) >= 3 and 9 <= abs(median) <= 15 and same_direction >= .75
    return dict(measured_notes=len(shifts), total_notes=len(intervals),
                median_semitones=round(median, 2),
                median_abs_semitones=round(float(np.median(np.abs(shifts))), 2),
                possible_octave=bool(octave))


def check_pitch(audio, rate, intervals, offset):
    if len(audio) < rate * .1:
        return None
    track = parselmouth.Sound(audio, rate).to_pitch_ac(
        time_step=.01, pitch_floor=50, pitch_ceiling=1600)
    return compare_notes(track.xs(), track.selected_array["frequency"], intervals, offset)


def pitch_warning(stats):
    if not stats or not stats["possible_octave"]:
        return None
    return (f"疑似八度错位：干声相对谱面中位偏差 {stats['median_semitones']:+.2f} 半音"
            f"（可测 {stats['measured_notes']}/{stats['total_notes']} 个音符）。"
            "请对照原音核对调性、时间偏移和基频提取，未自动移调。")
