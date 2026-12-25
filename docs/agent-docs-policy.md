# Content policy for package documentation

Coding agents read the files that Studio copies from our packages into a project. See [what that means](agent-docs.md). This policy covers every file in a
`Documentation/` folder of this repository and everything that the build adds to `content/docs/` of a package.

1. **Facts only.** Describe what an activity does, its properties, limits and errors. An order to the reader, such as "Set the property", is fine.
2. **Nothing for agents.** Do not speak to an agent, a model or an assistant, and do not try to change how it works. This also holds for
   good advice. Put help for agents into a skill that the user installs on purpose.
3. **No files that agents load on their own**, such as `AGENTS.md`, `CLAUDE.md` or `SKILL.md`, and no scripts.
4. **Nothing hidden.** No invisible characters and no encoded text. Describe an example in words instead.
5. **Links only to approved hosts.** Use a link within the package if you can. In examples use reserved names, such as `example.com`.

| Host | Reason |
| --- | --- |
| `docs.uipath.com` | Product documentation of UiPath |
| `github.com` | Guides, samples and releases of this repository |
| `www.pcisecuritystandards.org` | The rule for masking card numbers |

A new host needs a reason in this table and an entry in [agent-docs-policy.json](../tools/release-checks/agent-docs-policy.json), in the same pull
request. A test compares the two lists.

## The check

CI packs all packages and runs the check on them. Any finding fails the job, also one with the severity `info`. To run it yourself:

```sh
dotnet build -c Release
dotnet pack --no-restore -c Release -o artifacts/docs -p:MinVerVersionOverride=2.0.0-local.1
dotnet src/Super.Cli/bin/Release/net10.0/Super.Cli.dll deps agent-docs --feed artifacts/docs --policy tools/release-checks/agent-docs-policy.json
```

The check finds known patterns only. A reviewer still reads each change of the documentation with this policy in mind. If it reports a sentence that is
fine, write the sentence in another way. Do not add an exception.
