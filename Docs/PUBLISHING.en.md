# Pre-publication checklist

[简体中文](PUBLISHING.md) | **English** | [日本語](PUBLISHING.ja.md) | [한국어](PUBLISHING.ko.md)

Publish only this source repository. Keep personal working directories, backups, caches, recordings and model directories outside it. Leave generated data out of the repository. Other users can run the smoke test to generate their own practice inputs locally.

## Review the files you plan to commit

With Git installed, run these commands from the repository root. The checker reads the versions of files in the Git index. If you started from a source archive, initialize Git first and stage only the source files, scripts, workflows, licenses and documentation you have reviewed.

~~~sh
git status --short
git ls-files
git diff --cached --stat
python scripts/check_public.py
git diff --cached --check
~~~

Read every file before the first commit. For later changes, use `git diff --cached`. The automated check enforces limits on file types, directories, size and encoding. It also flags absolute paths that may identify a user, credentials, binary references and embedded resources. It cannot detect every piece of private text or establish whether you have permission to publish a file. Review the files yourself. CI repeats the check, but you should still run it locally before pushing to a public repository.

Keep documentation about sideloading, editor compatibility and metadata to general directory conventions, file format concepts and verification steps. Use placeholders and paths outside the repository, such as `<voicebank-id>`, `Example Voicebank`, `Example Studio` and `../local-lab/...`. Omit personal absolute paths, account names, device names, actual voicebank names, product keys, registration or signature records, editor patches and the original voicebank license text. Remove the same details from logs, screenshots and error output before posting them in public issues.

## Files to keep out of Git

| Material | Why and what to do |
| --- | --- |
| Recordings, previews, scores, lyrics, audio samples, subtitles, images or third-party pronunciation libraries | Even short excerpts can contain material you lack permission to distribute. Reproduce problems with a minimal input you wrote yourself or run the smoke test with random numerical data. |
| Pretrained and fine-tuned models, weights, clips, features, embeddings and checkpoints | These can retain characteristics of recordings and information about the base model. Check redistribution terms for models and source materials separately. |
| `inputs.json`, `gui.json`, training reports, error logs, screenshots, configuration files and access URLs | These may expose usernames, full paths, input file names, tokens and device details. When reporting a problem, share only the necessary fields after removing sensitive information. |
| Editor patches, product keys, registration or signature records, activation information, and licenses or images copied from other voicebanks | These belong to specific software or voicebanks and cannot be published as general-purpose materials. Limit sideloading instructions to general directory conventions and verification steps. Use placeholder paths and your own materials in examples. |
| Python virtual environments, dependency wheels, SDKs, build outputs, deployment directories, old repositories and previous archives | The setup script recreates the environment from source. Never zip and upload the entire parent directory of your local project. |

`.gitignore` helps prevent accidental additions but cannot hide files Git already tracks. If you accidentally staged a file, remove it from the index before committing and keep the local copy. If the material appeared in an earlier commit, inspect all branches, tags and commit history first. For a fresh release, consider creating a clean repository from the reviewed source files and leaving the old `.git` directory behind.

## Check the translated guides

Keep the original filenames for Chinese. The only Markdown files at the repository root are `README*.md`, `AGENTS.md`, and `CLAUDE.md`. Place other project guides, including translations of `AGENTS.md`, in `Docs/`. Keep module READMEs in their respective directories. For translations, add the language code before `.md`, as in `README.en.md`, `README.ja.md`, and `README.ko.md`. Follow the shortcuts on each homepage. Check that links stay in the selected language, section links reach the intended headings, and the language switcher opens the same guide in each language. Verify command options, file paths, and configuration keys against the tools.

When adding a language, update the language links on every page and the `$readmes` list in the [Windows packaging script](../RynthV.CSharp/publish.ps1). Check the RynthV and OpenSV guides in the extracted package.

## Reproduce the test and package the source

Run these commands in a clean copy without local models. Wait for the training script to report `PASS`.

~~~sh
python scripts/setup.py --cpu
python scripts/train.py smoke
~~~

After the first commit, you can build a source archive from a reviewed commit. The command below packages only files tracked at `HEAD`. It leaves out the local virtual environment and uncommitted changes.

~~~sh
git archive --format=zip --prefix=OPSVTrain/ --output=../OPSVTrain-source.zip HEAD
~~~

Check the archive’s file listing as well. Include `LICENSE`, `Docs/NOTICE.md` and the upstream license notices in the release. Users can run the repository’s build scripts on their own computers to produce the Windows application. Review the application package and the source archive separately because their contents differ.
