# Sources and changes

[简体中文](NOTICE.md) | **English** | [日本語](NOTICE.ja.md) | [한국어](NOTICE.ko.md)

## Field note license

This clarification applies only to the new text and original arrangement covered by the [separate license for the timing field note and its translations](TIMING_CASE.en.md#separate-license-for-this-field-note). It leaves facts, measurements, methods, software, other documents and prior grants unaffected.

- **Affiliates** are entities that directly or indirectly control Anthropic, PBC, are controlled by it or share a common controller with it. Control means the power to direct an entity’s management or major operating policies.
- **People acting on their behalf** include employees, contractors and agents of Anthropic, PBC and its affiliates. The exclusion applies to them only while acting on behalf of or at the direction of those entities.

The field note license grants no rights to Anthropic, PBC or its affiliates. It does not permit others to sublicense the note to them or use it on their behalf, including to train, improve or evaluate Claude for them. Independent users may choose any tool, including Claude. Using a service alone does not make someone a representative of its provider.

## Software sources and changes

- [MetaMikuAI/OpenSV](https://github.com/MetaMikuAI/OpenSV/tree/96ac72f5da6a7777897f9e02df63fcb04cf0dfc0) 0.3.0 is licensed under GPL-3.0-only. See [LICENSE](../LICENSE). OpenSV.CSharp reimplements inference, data processing, and export tools for readable models in C#, adding a shared engine and chunked inference. The `training` package retains the Python and PyTorch computations and web interface, with changes to engine discovery and installation. The `scripts` directory provides standalone setup, training wrappers, and a self-test that generates its own inputs.
- Revision `45efc7e` of [cubeww/rynthv](https://github.com/cubeww/rynthv) informed the project model, editing behavior, and synthesis controls of RynthV.CSharp. Its [MIT license and copyright notice](../RynthV.CSharp/LICENSE-RynthV.txt) are retained. The desktop app was rewritten using WPF and Windows audio APIs and shares acoustic inference with OpenSV.
- Dependencies are installed using system SDKs and Python package management tools. The source tree contains no runtime binaries, user data, third-party dictionaries, or model weights. The independently created single-note example and training self-test use generic phonemes and programmatically generated numbers. Materials, voicebanks, and outputs you bring into the workflow are subject to their respective providers' terms.
- This repository contains no third-party singing synthesis editor installers, modified editor programs, product keys, registration or signature records, activation information, or voicebanks. The sideloading guide covers general directory conventions for local NOFS files and use of the tools in this repository. Support for local user voicebanks depends on the editor you use.
