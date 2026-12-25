# Rules for coding agents

- Put `Assisted-by: <agent>:<model>` into the last paragraph of every commit message, for example
  `Assisted-by: codex:gpt-5`. Do this even if your tool adds a trailer of its own.
- Never edit `.super/provenance.json`. It holds reviews, and only the person who reviewed a file adds one.
- Never use `git commit --no-verify`, and never change `checks/`, `.githooks/`, `.github/` or
  `azure-pipelines.yml` without a request to do exactly that.
- Keep Super Initialize the first activity of every entry point.
- Never write a password, a token or a key into a file. Use an Orchestrator asset.
