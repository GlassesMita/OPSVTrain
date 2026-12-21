# Sideload a NOFS voicebank and add its artwork and license

[简体中文](SIDELOAD.md) | **English** | [日本語](SIDELOAD.ja.md) | [한국어](SIDELOAD.ko.md)

After training with the [voicebank workflow](WORKFLOW.en.md), the agent picks up from the latest successful export. The user can leave the files as they are. The script validates and installs the NOFS file. The agent handles Profile, Background and `LICENSE.txt` directly. The script takes no image or license arguments and never downloads, copies or rewrites those files.

## 1. Confirm the target

- To use the voicebank in OpenSV or RynthV, load `trained.nofs` directly. Test local playback and loading in an external editor separately.
- The target editor must support local user voicebanks. Use a compatible, readable, indexed base model you have permission to modify. The C# exporter replaces the acoustic model in its original record, preserving the index and other records. A DNNI directory produces a flat container. Changing the extension cannot give it an index.
- Find the user data directory in the editor settings or software report and check its `databases` directory. A machine may have multiple user databases. Keep files out of the application's installation directory. If an editor requires official installation or registration, follow its official procedure. This project supplies no editor patches, keys, signatures or registration data.
- Save your projects and close the editor first. The agent should never force the editor to quit. If the editor is still running, use `--stage-only` to prepare a local candidate file.

## 2. Install the NOFS file

~~~sh
python scripts/session.py status
python scripts/session.py sideload --name "Example Voicebank" --vendor "Example Studio" --version 100
~~~

On Windows, the script checks the current user's Documents and application data directories. If it finds several candidates or none, append `--database "confirmed path to the user database"` to the command. Specify the existing `databases` directory itself, without a voicebank subdirectory. On other systems, the agent should verify and specify the path explicitly. If you used `--work`, include the same option and value in every command.

The NOFS file stores `.name`, `.vendor` and `.version` internally. The script updates the filename and version together, reads the file back to verify it and renders again using the same score, dictionary and seed. The two WAV files should be identical. Once the directory checks pass, the new installation's `delivery.path` is recorded as an absolute path without `..`, even if you supplied a relative path.

- The default folder name is `Display Name vVersion`. Set a different directory name with `--folder`. Use a unique combination of display name and version. For side-by-side comparisons, give the two versions distinct display names so older projects can select the right one.
- Rerunning the command reuses an identical file. If the directory contains different content, the script stops and preserves the existing voicebank. Check what the existing voicebank is used for before choosing a new name and version.
- `--stage-only` only validates and stages the file. To install it, rerun the command without that option. Then add the artwork and license to the actual destination directory.
- To inspect a container separately, run `python scripts/voice_stage.py inspect "path to file"`. When using `voice_stage.py stage` by itself, remove the old `--profile`, `--background` and `--license` options. It writes only the NOFS file to a new directory. The additional render and database installation are part of `session.py sideload`.

## 3. Have the agent prepare the artwork and license directly

The user can choose separate sources for the profile image and background. For example, they can provide a profile image and ask the agent to find a full-body illustration.

**When the user provides an image**, use the supplied file or link and confirm the character, version and intended use. If a suitable PNG is available, import it directly and preserve the original image.

**When the user asks the agent to find an image**, search by character, work and intended use. Check the original artist's page or official asset page first. Review the full image and usage terms, then download an original image permitted for that use. Verify the source, creator, permitted uses and attribution requirements, and give the user a link to the source page. Avoid search thumbnails, watermarked previews and webpages saved as PNGs. If no suitable image is available, identify the missing item and ask the user for an image or a usable source.

Place each file alongside the NOFS file identified by `delivery.path`. The following filenames come from the [tested environment](TEST_ENVIRONMENT.en.md). Adjust them to the target editor's requirements. In this Windows example, `license.txt` corresponds to the user's `LICENSE.txt`.

~~~text
databases/
  Example Voicebank v100/
    voice.100.nofs
    profile.png
    background.png
    license.txt
~~~

| File | What the agent does directly |
| --- | --- |
| `profile.png` | Choose the user's image or one from a verified source. Check that the subject is recognizable at thumbnail size and place the file in the same directory as required by the editor. |
| `background.png` | Use the original PNG character illustration with genuinely transparent areas. Check that the background shows through and the character is fully visible. Keep it free of added background colors, borders, text and collages. A white background or a checkerboard baked into the image does not qualify. |
| `license.txt` | If the user supplies license text, preserve it verbatim. If they supply specific terms, document the name, version, credits, permitted uses and restrictions as requested. Keep required image credits separate. Ask for any missing terms and avoid granting commercial use or redistribution rights without authorization. |

Check for existing files before importing. Leave identical files in place and preserve any files the user has edited separately. Permissions for the voicebank, recordings and images are independent. Do not reuse another voicebank's artwork or license or apply the repository's code license to these materials. Before sharing publicly, verify the permissions for each item separately.

## 4. Verify the installation in SV

1. Check the four files in the destination directory. Confirm that the display name, vendor and version match this export.
2. Restart the editor, select the target voicebank in the list and check the profile image and transparent illustration. If an older project stored a different display name, select the voicebank again.
3. Synthesize a short score with low, middle and high notes and export the dry vocals. Listen for pronunciation, note onsets and endings, silence and clipping. If you hear nothing, first check the selected voicebank, track mute setting, language, dictionary and the editor's format support.
4. Report each result separately to the user. Confirm whether the NOFS file was installed, whether all accompanying files are present, whether the editor recognized the voicebank and whether synthesis actually ran. If you only tested the local engine preview, state that synthesis in SV remains unverified.

Keep the working directory, screenshots, logs and all voicebank materials on the local machine. For public reports, follow the [sanitized example](TEST_ENVIRONMENT.en.md) and the [pre-publication checklist](PUBLISHING.en.md).
