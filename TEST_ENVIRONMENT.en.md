# Test environment and scope of verification

[简体中文](TEST_ENVIRONMENT.md) | **English** | [日本語](TEST_ENVIRONMENT.ja.md) | [한국어](TEST_ENVIRONMENT.ko.md)

The user provided the following software report from the local machine. Installation paths, user directories and the time of day have been removed. The product names, versions, build date and relevant system details are preserved as reported by the software so an agent can compare test conditions.

~~~text
Synthesizer V Studio Pro 1.11.0b1
Synthesizer V Engine 2.8.1
© 2020-2022 Dreamtonics Co., Ltd.

== System information ==
CPU: AuthenticAMD 3789 MHz 8 cores 16 threads
CPU features: SSE, SSE2, SSE3, SSSE3, SSE4.1, SSE4.2, AVX, AVX2, AVX512F, FMA3
Memory: 32041 MBytes
Operating system: Windows 11 64 bits
User language: zh
User region: CN
Installation path: <omitted>
Application directory: <editor user data directory>

== Type checks ==
sizeof(int) = 4
sizeof(long) = 4
sizeof(void*) = 8

Report generated on 20 Dec 2026.
Built on Nov 25 2023.
~~~

## Training setup and timings

This test used the CPU throughout. The system detected an integrated Radeon 780M, but the installed PyTorch build was CPU-only. Training, validation and loss computation all ran on the CPU. The comparison used the following setup.

| Item | Test configuration |
| --- | --- |
| System and hardware | Windows 11 x64, AMD Ryzen 7 8745HS, 8 cores and 16 threads. The system reported about 31.3 GiB of available physical memory. |
| Training environment | Python 3.13.18 x64, PyTorch 2.11.0+cpu, .NET SDK 11.0.100, target framework net10.0 |
| Device and threads | `device=cpu`, `loss_device=cpu`, `--threads 4`. The OpenMP, MKL and OpenBLAS thread counts and the processor count visible to .NET were all set to 4. |
| Training settings | `acoustic`, about 10.78 million trainable parameters, 5 steps with the first step for embedding warmup, validation and saving at every step, `multiresolution_stft_v1` loss |
| Inputs | 4 Mandarin WAV files paired with matching SVP files, 42 notes. The clips totaled 9.32 seconds, with 3 for training and 1 for validation. DTW was enabled and a separate 5.85-second score was used for the preview. |

### Three short training runs

The three runs were executed in sequence on the same machine. Each used the same materials, a fresh working directory and a separate empty test database. Timings cover the interval from command launch to exit, including subprocess overhead. All three runs selected step 5 and produced byte-for-byte identical preview WAV files.

| Stage | Run 1 | Run 2 | Run 3 | Mean |
| --- | ---: | ---: | ---: | ---: |
| `setup --reuse-env` — environment self-test | 12.55 s | 11.90 s | 13.80 s | 12.75 s |
| `label` — pairing, pitch detection, segmentation and alignment | 24.24 s | 25.59 s | 26.71 s | 25.51 s |
| `train` — training, NOFS export and WAV preview | 30.80 s | 32.73 s | 30.28 s | 31.27 s |
| `sideload` — metadata readback, repeat rendering and installation | 8.87 s | 9.17 s | 8.86 s | 8.97 s |
| **From labeling to writing the NOFS file** | **63.91 s** | **67.49 s** | **65.85 s** | **65.75 s** |

The total starts at `label` and excludes the environment self-test, initial downloads, manual review, preparation of accompanying files and SV startup. The `train` row already includes the backend time reported in `run/report.json`, which averaged 18.65 seconds. This covers model preparation, optimization, validation and saving. It cannot be used as the time for a single backward pass. To repeat the test, use the five-step command in the [workflow](WORKFLOW.en.md#steps-for-the-agent).

These inputs were spoken dialogue paired with approximate scores. All four pairs triggered possible octave mismatch warnings. With `--strict-pitch`, this would stop the process before training. After review, the tester used the default warning mode only for these test materials to time the entire workflow. Use matching recordings and scores for a full training run.

### Time estimates for longer jobs

The following CPU timings come from earlier completed jobs on the same development machine. They use the `seconds` field in `run/report.json` and exclude export and installation. The jobs used different data, loss functions and training scopes, and thread counts were not consistently recorded. These figures are listed separately to help with scheduling.

| Training scope and loss | Steps | Runs | Mean backend time |
| --- | ---: | ---: | ---: |
| Acoustic network, `multiresolution_stft_v1` | 60 | 2 | About 2 min 30 s. The two runs took 2 min and 3 min. |
| Embeddings only, `multiresolution_stft_v1` | 600 | 1 | About 24 min 44 s |
| Acoustic network, `mel_v1` | 900 | 1 | About 40 min 17 s |

Based on the two 60-step runs, a rough estimate for 100 steps under similar conditions is 3 to 5 minutes of backend time. Longer clips, validation set size, save frequency and system load all affect the duration. Run a trial with your own data and adjust `--seconds` based on the measured time. No GPU training results are available for comparison on this machine.

### First online installation

A separate test started from a fresh GitHub clone and used the system default Python 3.14.10 x64, .NET SDK 11.0.100 and PyTorch 2.16.0+cpu from the official package source. The first online `setup` covered the build, dependency downloads, installation and self-test. The log spanned about 4 min 45 s for this single measurement. Training and sideloading into a separate directory also succeeded. Download speed affects installation time.

## Interpreting the results

- The software versions come from the editor's About report. Matching version numbers alone cannot establish that another machine uses the same installation method, voicebank format or loading policy. These results imply no vendor endorsement or certification.
- In an environment that supported local user voicebanks, this machine previously loaded two versions of a test voicebank owned by the tester. The tester checked the name, profile image and transparent character artwork, then exported a two-track comparison, individual tracks and a mix from the editor. The exports were 48 kHz, 24-bit stereo. The sum of the individual tracks matched the mix, and no samples reached full scale. This earlier editor test is recorded separately from the automated repository tests below.
- The public tests generate inputs at runtime. The repository does not distribute actual training WAV files, lyrics, projects, models, dictionaries, original license texts for the materials or local job manifests.

## Local verification of the new workflow

This table records an earlier compatibility check using the Python 3.13 CPU environment described above. Repository CI uses the .NET 10 SDK separately.

| Check | Local result |
| --- | --- |
| Environment and self-test | Installed offline dependencies in a fresh virtual environment and trained a synthetic model for two steps. The mean squared error on held-out features fell from 0.0214286 to 0.0198405. |
| Inputs without scores | Three generated two-note WAV files and matching TXT files produced 3 editable SVP files. Segmentation and alignment yielded 4 training clips and 2 validation clips. |
| Existing scores | The first attempt stopped because 2 of the 6 local pairs had low coverage. Those two pairs were removed from the test copy only. The remaining 4 pairs produced 3 training clips and 1 validation clip. Pitch warnings remained, so this run served only to verify the workflow. |
| Training and resuming | A compatible base model owned by the tester was trained for 5 steps and then resumed to a total of 7. The runs selected steps 5 and 7 respectively. Both exports and previews were kept separately. The second preview was 48 kHz and 2.31 seconds long, with a peak of 0.198817 and RMS of 0.043133. |
| Installation checks | After changing the name and version, rendering the same score again produced a byte-for-byte identical WAV. Writing was blocked while the editor was running. An early test simulated the editor being closed. For all three timed runs above, the tester closed the editor and ran the sideload command directly, keeping the process check enabled and the regular user database untouched. |

These short runs verify the workflow. They cannot establish the final voice quality or an optimal step count. After installation, run the public tests from the virtual environment with `python -m unittest discover -s scripts -p "test_*.py"`. The optional indexed export test requires `OPSV_TEST_VOICE` and `OPSV_TEST_ENGINE`. Set them to your own readable, indexed base model and the compiled opensv-cs executable, respectively. The test is skipped if these are missing.

## Repeating the checks on another machine

Follow the [voicebank workflow](WORKFLOW.en.md) to sideload the voicebank and add the accompanying files. Restart the editor and check the name, vendor, version, profile image and character artwork. Select the voicebank, synthesize a short score in the editor and export the dry vocals. Check for audible vocals at the beginning, middle and end, correct pronunciation and any clipping. If you have only seen the voicebank in the list, record the result as “Recognized, synthesis still unverified.”

When sharing results, limit the details to OS and software versions, CPU architecture and thread count, memory, training device, number of input pairs, test audio duration and levels. Remove paths, machine names, usernames, voicebank identifiers, original phrases, tokens and logs. Keep unedited local reports, job directories and screenshots out of public issues.
