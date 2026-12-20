"""CPU checks of DNNI operators and audio losses using tiny synthetic inputs."""
import math
from pathlib import Path
import struct
import sys
import unittest

import torch
from torch.testing import assert_close

ROOT = Path(__file__).resolve().parents[1]
sys.path[:0] = [str(ROOT / "training"), str(ROOT / "scripts")]
from smoke_train import node, tensor
from opensv_train.components import Component, normalize
from opensv_train.format import Model
from opensv_train.network import Network
from opensv_train.vocoder import mel_bank, overlap, spectral_loss


def model(kind, *children, payload=b""):
    return Model(struct.pack("<II", 0x7FCA00FF, 1) + node(kind, *children, payload=payload))


class NetworkTests(unittest.TestCase):
    def test_bidirectional_gru_matches_torch_outputs_and_input_gradients(self):
        with torch.random.fork_rng(devices=[]):
            torch.random.default_generator.manual_seed(42)
            reference = torch.nn.GRU(2, 3, bidirectional=True)

        def direction(suffix):
            pairs = []
            for side in ("ih", "hh"):
                weights = getattr(reference, f"weight_{side}_l0{suffix}").detach()
                biases = getattr(reference, f"bias_{side}_l0{suffix}").detach()
                for weight, bias in zip(weights.chunk(3), biases.chunk(3)):
                    pairs.extend((tensor(weight.numpy()), tensor(bias.numpy())))
            return node("modl3", *pairs)

        network = Network(model("modl6", direction(""), direction("_reverse")).root)
        x = torch.tensor([[1., -2.], [0., 3.], [2., 0.5]], requires_grad=True)
        actual = network(x)
        expected, _ = reference(x)
        assert_close(actual, expected)
        assert_close(torch.autograd.grad(actual.sum(), x)[0], torch.autograd.grad(expected.sum(), x)[0])

    def test_dilated_convolution_respects_frame_order_and_padding(self):
        kernels = [tensor([[1, 0]]), tensor([[0, -2]]), tensor([[3, 1]])]
        network = Network(model("modl1", *kernels, tensor([1]), payload=struct.pack("<5i", 3, 2, 2, 2, 1)).root)
        x = torch.tensor([[1., 6.], [2., 7.], [3., 8.], [4., 9.], [5., 10.]])
        assert_close(network(x), torch.tensor([[6.], [11.], [-16.]]))


class ComponentTests(unittest.TestCase):
    def test_teacher_and_student_use_different_normalization(self):
        teacher = model("cmpu1", tensor([10, -1]), tensor([2, 4])).root
        student = model("cmpu0", tensor([0, -5]), tensor([16, 5]), tensor([-1, 1])).root
        raw = normalize(teacher, torch.tensor([[-1., 1.], [3., -1.]]), inverse=True)
        assert_close(raw, torch.tensor([[8., 3.], [16., -5.]]))
        assert_close(normalize(student, raw), torch.tensor([[0., 0.6], [1., -1.]]))

    def test_remapped_embedding_accumulates_gradients_in_student_columns(self):
        student = model("cmpg1", tensor([[1, 2], [3, 4]]))
        teacher = model("cmpg1", tensor([[5, 6, 7], [8, 9, 10]]))
        component = Component(student, teacher, "vocoder")
        component.add_embedding("phone", (0,), ["a", "b"], ["b", "a", "c"])
        result = component.lookup("phone", torch.tensor([[5., 8.], [6., 9.], [5., 8.]]))
        assert_close(result, torch.tensor([[2., 4.], [1., 3.], [2., 4.]]))
        result.sum().backward()
        assert_close(component.embeddings["phone"].grad, torch.tensor([[1., 2.], [1., 2.]]))
        with self.assertRaisesRegex(ValueError, "absent from student"):
            component.lookup("phone", torch.tensor([[7., 10.]]))


class VocoderTests(unittest.TestCase):
    def test_overlap_trims_edges_and_adds_shared_samples(self):
        frames = torch.arange(1., 9.).reshape(2, 4).requires_grad_()
        signal = overlap(frames, hop=2, offset=1, length=4)
        assert_close(signal, torch.tensor([2., 8., 10., 7.]))
        signal.backward(torch.arange(1., 5.))
        assert_close(frames.grad, torch.tensor([[0., 1., 2., 3.], [2., 3., 4., 0.]]))

    def test_mel_triangle_has_asymmetric_slopes_in_hz(self):
        # The mel midpoint of 0 and 2100 Hz is 700 Hz. Each FFT bin spans 350 Hz.
        bank = mel_bank(5600, 16, 1, low=0, high=2100)
        assert_close(bank, torch.tensor([[0., .5, 1., .75, .5, .25, 0., 0., 0.]]))

    def test_spectral_loss_of_scaled_impulse(self):
        # A centered impulse gives every frequency bin the same magnitude at every FFT size.
        audio = torch.tensor([2.], requires_grad=True)
        loss = spectral_loss(audio, torch.ones(1))
        assert_close(loss, torch.tensor(1 + math.log(2)))
        loss.backward()
        assert_close(audio.grad, torch.tensor([1.5]))


if __name__ == "__main__":
    unittest.main()
