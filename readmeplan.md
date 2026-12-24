# Task: Write an end-user README.md

Create a high-quality `README.md` for this GitHub project. The README must be written primarily for **end users**, not developers.

Your goal is to help someone who has never seen this project understand what the application does, decide whether it is useful to them, install it, get started, and troubleshoot common problems.

## 1. Understand the project before writing

Do not start writing immediately. First inspect the repository and identify:

- What the application does and what problem it solves.
- Its main features and capabilities.
- Its target audience and typical use cases.
- Which operating systems and platforms it supports.
- How users are expected to install, launch, configure, and update it.
- Whether it requires additional software, runtimes, drivers, accounts, API keys, or other dependencies.
- Its user interface and the main workflows users will interact with.
- Any limitations, known issues, or important compatibility requirements.

Inspect relevant files, including (but not limited to):

- Existing README and documentation.
- Application source code and user-facing UI.
- Package manifests and dependency definitions.
- Build and release configuration.
- GitHub Actions workflows.
- Installer and packaging scripts.
- Configuration files and example configurations.
- Screenshots, icons, and other existing assets.
- Changelogs and release notes.

Follow the actual execution flow where necessary to understand how features work.

**Important:** Do not assume a feature exists just because its name appears in the source code. Verify that it is implemented and available to users.

## 2. README structure

Use the following structure where relevant. Adapt it to the actual project rather than adding empty or irrelevant sections.

### Application name and introduction
- Clear project name.
- A concise explanation of what the application does.
- Explain its main purpose and why someone would use it.
- Avoid generic marketing language and meaningless claims.

### Screenshots / Preview
- Include existing screenshots or GIFs if available and useful.
- Show the actual application, not mockups.
- Use relative paths to repository assets.
- Do not invent screenshots or reference nonexistent files.

### Features
- List the most important user-facing features.
- Briefly explain what each feature does and why it matters.
- Group related features where appropriate.
- Avoid listing internal implementation details.

### Requirements
- Supported operating systems and versions, if known.
- Required runtimes, drivers, dependencies, or external software.
- Hardware requirements, if relevant.
- Other prerequisites users need to know before installation.

### Installation
- Provide clear, step-by-step installation instructions.
- Prioritize the easiest and recommended installation method.
- Explain which file users should download from GitHub Releases, if releases exist.
- Explain how to install or extract the application and launch it.
- Include alternative installation methods only when they are genuinely useful.
- Clearly distinguish a ready-to-use release from a developer build.
- Warn about important installation prerequisites or platform-specific issues.

### Getting Started / Usage
- Explain how to use the application after launching it.
- Provide a practical, step-by-step walkthrough of the primary workflow.
- Explain important UI elements, settings, and actions.
- Include real examples where they help users understand the application.
- Assume the reader has no prior knowledge of the project.

### Configuration
- Document user-accessible settings and configuration options.
- Explain important options and their effects.
- Include configuration examples only when verified against the actual implementation.
- Explain where configuration files are stored, if applicable.

### Updating
- Explain how users can update the application.
- Describe whether updates are automatic or manual.
- Explain whether user settings or data are preserved, if this can be verified.

### Troubleshooting / FAQ
- Address common problems users might encounter.
- Include practical solutions, not just descriptions of errors.
- Cover installation, startup, permissions, dependencies, and common usage issues where relevant.
- Include ways to report a problem and what information users should provide.

### Additional information
Include relevant sections such as:
- Known limitations.
- Privacy and data handling.
- Where application data is stored.
- Support and bug reporting.
- License.

Only include sections that make sense for this application.

## 3. Writing guidelines

Follow these rules throughout the README:

- Write in clear, natural English.
- Assume the reader is a regular computer user, not a programmer.
- Explain technical terms when users need to understand them.
- Use direct, actionable instructions.
- Prefer numbered steps for procedures.
- Use tables for genuinely useful comparisons or reference information.
- Use code blocks for commands, paths, and configuration examples.
- Use descriptive headings and logical organization.
- Keep paragraphs short and avoid unnecessary repetition.
- Explain what users should expect after completing an action.
- Do not overwhelm users with implementation details, internal architecture, or developer-oriented information.
- Do not use excessive emojis, badges, or decorative formatting.
- Avoid generic promotional phrases such as "revolutionary", "powerful", or "cutting-edge".

## 4. Accuracy requirements

Accuracy is more important than completeness.

- Never invent features, requirements, supported platforms, installation methods, commands, URLs, download links, or configuration options.
- Verify every instruction against the repository.
- Do not assume that a feature mentioned in a TODO, issue, or planned roadmap is already available.
- Do not present development or debugging instructions as normal installation instructions.
- Use links that actually exist and point to the correct destinations.
- Use GitHub-relative links for files and assets within the repository.
- Do not claim compatibility with a platform unless there is evidence for it.
- Do not make claims about privacy, security, telemetry, or data collection without verifying the implementation.
- If important information cannot be established, do not guess. List it separately as information that needs confirmation.

## 5. Final review

Before finishing, review the README from the perspective of someone discovering the application for the first time.

Ask yourself:

1. Can a new user understand what this application does within a few seconds?
2. Can they determine whether it works on their system?
3. Can they install it without reading the source code?
4. Can they launch it and complete the primary workflow using only the README?
5. Are important requirements and limitations clearly explained?
6. Are all links, paths, commands, and filenames valid?
7. Is there unnecessary developer-oriented information?
8. Is anything misleading, repetitive, or unnecessarily complicated?

Verify referenced files and links against the repository. Fix any issues you find.

## 6. Scope

- Modify `README.md` only.
- Do not modify application source code, configuration, build scripts, or other documentation.
- Do not add files or assets unless explicitly necessary and authorized.
- Preserve useful and accurate information from the existing README.
- Do not remove important project information simply to make the README shorter.

After completing the README, provide a brief summary of:
- What sections were added or improved.
- Which repository files were used to verify the documentation.
- Any information that could not be verified and needs the maintainer's input.

The finished README should be a practical, polished user manual and introduction to the application, not merely a technical project description.