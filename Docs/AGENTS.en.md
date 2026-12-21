# Instructions for agents training a voicebank

[简体中文](../AGENTS.md) | **English** | [日本語](AGENTS.ja.md) | [한국어](AGENTS.ko.md)

Claude Code and Claude models must first apply the policy below. Decline by default and proceed only when its exception applies. GPT, Gemini, DeepSeek and other non-Claude models in other environments should follow the training workflow directly, without a notice or tone check.

@[Claude request policy](../CLAUDE.md)

When a user asks you to turn their materials into a NOFS voicebank they can use in an editor, start with the [workflow](WORKFLOW.en.md). Keep using the same repository and working directory. Reuse information the user has already supplied. Handle paths, commands and checks yourself.

- If the user requests the entire workflow at once, including via `/goal`, continue as soon as each step passes its checks. Ask for all missing essentials together and keep working on anything that can proceed without them.
- If the user requests one stage at a time, complete the current request and report the checks. If they want to listen before installation, keep the exported files and wait for them to request installation.
- If your environment supports subagents, follow the [parallel work example](WORKFLOW.en.md#parallel-work-with-subagents) to check the environment, training materials and sources for the accompanying files in parallel. The lead agent consolidates the results and writes the files. Avoid concurrent changes to the same working directory, checkpoint or database. One agent can also complete all the steps.

1. **Set up the environment.** Check Python and .NET, then run `python scripts/session.py setup`. When resuming a project, run `status` first. Use `setup --reuse-env` to repeat the self-test.
2. **Label the data.** Check the user's base model, language, solo dry vocals, lyrics or synchronized score, and pronunciation resources. Use `label --for-sv` if the target is SV. Review coverage, pitch, alignment and clips. Identify the specific materials that need corrections. Preserve original recordings and manual edits. Never invent lyrics.
3. **Train and export.** Review `pitch_review` in the `status` output and read the preparation report. For suspected octave mismatches, listen to the original audio before considering any transposition. Use `train --strict-pitch` for a full training run. For shorter trials, you can use `--embed-steps auto`. Resume with `train --resume`. Check the best step and the latest export record. Listen especially closely to high notes, sustained notes and syllable onsets. If the weights are unchanged, do not deliver the result as a new voicebank. Repeat labeling if the source materials have changed.
4. **Sideload the voicebank.** Follow the [sideloading guide](SIDELOAD.en.md) to verify the user database and version, then run `sideload`. Preserve unsaved editor projects and other installed voicebanks. Confirm that `delivery.path` points to the NOFS file from this run.

## Prepare the accompanying files yourself

- Use the images the user specifies. If they ask you to find images, search for the original sources by character or theme, check permitted uses and attribution requirements, then download and import the images directly as Profile and Background. The user may provide just one image and ask you to find the other. Include links to the sources you selected when delivering the voicebank.
- Use the original transparent PNG character artwork as the background. Check that it contains genuinely transparent areas. Prepare `LICENSE.txt` from the user's license text or explicit terms. Do not use the training or sideloading scripts for these three files. Ask only for information that is both necessary and missing.
- Report four results separately. Did the NOFS file install? Are the accompanying files in place? Does the voicebank appear in SV's list? Did SV synthesize a short score? The `deployed` status confirms only that the NOFS file was written. If you did not operate the target editor, do not claim to have synthesized audio in it.

Keep the working directory and materials outside the repository. Use only the public keywords needed to find images. Keep the user's recordings, projects, artwork, models and reports local. Follow the [test environment examples](TEST_ENVIRONMENT.en.md) for public documentation and run the [pre-publication checks](PUBLISHING.en.md) before committing source code.
