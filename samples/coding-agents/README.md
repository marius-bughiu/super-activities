# Ask Claude Code about a folder

[Main.xaml](Main.xaml) is a Visual Basic workflow with the [coding agent activities](../../docs/coding-agents.md). It
asks Claude Code a question about the files in a folder and returns the answer as JSON. The agent can read the files and cannot change them.

| Argument | Meaning |
| --- | --- |
| `in_Folder` | Full path of a folder with only the files for the question |
| `in_ApiKey` | API key of the Claude Console, from the password of a Credential asset |
| `in_Question` | Your question |
| `out_Answer` | JSON with `answer` and the list `files` |

## Run it

**A run costs money** and sends the files that the agent reads to Anthropic. Use synthetic files.

1. Install [Claude Code](https://code.claude.com/docs/en/setup) for the user of the robot. Check that this account finds `claude`. On Windows
   use the native installer. The step refuses the JSON Schema for a `.cmd` file, because `cmd.exe` could read a part of it as a command.
2. Create a Visual Basic project for Windows or cross-platform. Install `M.Super.CodingAgents.Activities` and
   `UiPath.System.Activities`, and copy the file into it.
3. Run it with values for the three inputs. The run ends after 5 minutes, 20 turns or an estimated US dollar.

## Try the limits

- Change **Access** to **Edit files**. The scope throws `CodingAgentNotAllowedException`, because the project does not permit it.
- Ask for a new file. The agent has no tool to write one.
- Change **Agent** to **Codex**, clear **Max turns** and **Max cost (USD)** and use an API key of OpenAI.

The names of the steps with your text start with `Private:`, so the Robot's Verbose log leaves it out.

The [test](../../tests/Super.CodingAgents.Activities.Tests/SampleTests.cs) runs this file with a program that stands in for Claude
Code. It has not run with the real one.
