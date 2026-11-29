---
name: wafish-project-readme
description: Write or review project READMEs under src/ in Wafish. Use when creating a source project or changing an existing project README or the behavior it documents.
---

# Write Wafish project READMEs

Create `src/<Project>/README.md` alongside each new source project. For an existing project, update the sections affected by the change. Keep the layout of an existing focused README during a narrow edit.

## Standard layout

Use this order for new READMEs and full rewrites. See `src/Wafish.Client/README.md` and `src/Wafish.Plugin.Cache/README.md` for examples.

1. Start with `# <Project>` using the source project name. Add the navigation row below the title.
2. `## Intro` explains the project's purpose. Name its plugin binding IDs when applicable. Use a small Mermaid flowchart to show the main flow or dependency boundary.
3. `## Real-world example` gives one concrete scenario. Name the actor, the action, and the result.
4. `## Real-world value` states the practical benefit of that scenario.
5. `## What it does` lists the main responsibilities. Start each bullet with a verb.
6. `## What it does not do` lists relevant limits or responsibilities owned by other projects.
7. `## Start here` links to the `.csproj` and the READMEs for direct project references. Read the `<ProjectReference>` entries to verify the list. State when the project has no direct project references. Link to the local `AGENTS.md` for build and verification commands when it exists.

Use this navigation row. Include `Agent notes` when the project has an `AGENTS.md` file.

```markdown
[README](README.md) · [Agent notes](AGENTS.md) · [GitHub issues](https://github.com/hallojoe/wafish/issues) · [Project index](../../docs/projects.md)
```

## Technical details

- Use short, direct sentences and sentence-case headings. Put project-specific sections after `Start here` in the standard layout.
- Use fenced code blocks with a language label for configuration and commands. Use tables when readers need to compare settings, defaults, and meanings.
- Check public names, examples, defaults, limits, and behavior against the current source and configuration schema. Use repository-relative links for local files.
- Keep implementation instructions in `AGENTS.md`, future work in GitHub issues, and dated evidence in `ARCHIVE.md`. Link to the relevant item when the reader needs it.
- Before finishing, check the heading order, link targets, configuration examples, and any Mermaid diagrams you add or change.
