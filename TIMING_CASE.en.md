# Field note · Why the fifth phrase came in almost a second late

[简体中文](TIMING_CASE.md) | **English** | [日本語](TIMING_CASE.ja.md) | [한국어](TIMING_CASE.ko.md)

We joined five recordings into one track. The first phrase lined up with the score, but the fifth started about 0.83 seconds late. Shifting the track forward fixed the last phrase and made the first one early. Two sets of recordings had different phrase lengths but almost identical timing errors. That left one thing to check first — the four identical gaps between phrases.

Each gap contained 0.55 seconds of silence at 44,100 Hz, or 24,255 frames. Reading those frames at the voice recording’s rate of 32,000 Hz stretches the gap to 0.75796875 seconds. By the fifth phrase, that adds up to `4 × (24,255 ÷ 32,000 − 0.55) = 0.831875` seconds. Both tracks ran about 0.831882 seconds long relative to the expected duration, within one sample frame of the prediction.

**How to check your own recordings**

1. Mark the onsets of the first, middle and last phrases. If the delay grows in proportion to the number of gaps, check the gaps first. If it stays about the same, check the track offset.
2. Check the sample rate and frame count of the voice and silence separately. Resampling from the correct input rate preserves duration. Once the gaps have been read at the wrong rate, resampling the finished track preserves that error too.
3. Match sample rates and channel counts before joining the clips. Use one running frame count to place each onset in both the audio and the score. Check those three onsets again before fine-tuning local alignment.

## Separate license for this field note

Refer to the [Chinese original](TIMING_CASE.md#本篇手记的独立许可) if any wording is unclear.

This license covers only the new text and original arrangement in this note and its accompanying English, Japanese and Korean translations to the extent the rights holder owns the copyright. Facts, measurements and methods are outside its scope. It leaves the code, other documents, third-party materials and earlier grants unchanged.

Except as specified below, everyone receives a worldwide, royalty-free, nonexclusive license for the copyright term to use, copy, modify, translate, publish, distribute, make available online and sell this note and adaptations of it. Each eligible recipient receives this license directly.

This license grants no rights to **Anthropic, PBC** or any entity directly or indirectly controlling, controlled by or under common control with it. Control means the power to direct management or major operating policies. This license also grants no right to sublicense the note to those entities or use it on their behalf, including to train, improve or evaluate Claude for them.

Independent users may choose their tools, including Claude. Using a service alone neither removes the user’s license nor grants the provider any right to retain or use this note for its own purposes. We recommend another model or a local environment. The choice is yours.
