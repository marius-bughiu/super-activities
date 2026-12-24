import contextlib
import io
import json
import unittest
from unittest.mock import patch

import check_commands as check


def document(*names):
    return json.dumps({"Result": "Success", "Data": {"Subcommands": [{"Name": name} for name in names]}}) + "\nTypical workflow: ..."


class CommandTests(unittest.TestCase):
    def run_main(self, *args, **patches):
        output = io.StringIO()
        with patch("sys.argv", ["check", *args]), contextlib.ExitStack() as stack, \
                contextlib.redirect_stdout(output), contextlib.redirect_stderr(output):
            for name, value in patches.items():
                stack.enter_context(patch.object(check, name, value))
            return check.main(), output.getvalue()

    def test_table_is_complete_and_sorted(self):
        commands, aliases, reviewed = check.load_table()
        self.assertGreater(len(commands), 1500)
        self.assertEqual(reviewed["groups"], ["coder", "context-grounding"])
        self.assertEqual(aliases, {"orchestrator": "or"})

    def test_help_is_walked_down_to_every_command(self):
        helps = {
            "": document("login [options]", "rpa", "or|orchestrator", "help [command]"),
            "login": document("status"),
            "rpa": document("analyze [path]", "publish", "obliterate <name>"),
            "or": document("jobs"),
            "or jobs": document("list", "evaporate"),
        }
        found = check.walk(lambda path: helps.get(path, "Usage: uip"))
        self.assertEqual(found, {"login", "login status", "rpa", "rpa analyze", "rpa publish", "rpa obliterate",
                                 "or", "orchestrator", "or jobs", "or jobs list", "or jobs evaporate"})
        self.assertEqual(check.missing(found, *check.load_table()), ["or jobs evaporate", "rpa obliterate"])

    def test_a_new_command_or_alias_fails(self):
        known = {"login", "rpa", "rpa analyze", "rpa publish"}
        self.assertEqual(self.run_main("--installed", walk=lambda: known)[0], 0)
        for name in ("rpa obliterate", "automation"):
            code, text = self.run_main("--published", download=lambda: (known | {name}, set()))
            self.assertEqual(code, 1)
            self.assertIn("uip " + name, text)

    def test_a_group_without_readable_help_needs_a_review(self):
        known = {"login", "rpa", "rpa analyze", "rpa publish", "context-grounding", "codedagent run"}
        reviewed = {"context-grounding", "codedagent run"}
        self.assertEqual(self.run_main("--published", download=lambda: (known, reviewed))[0], 0)
        code, text = self.run_main("--published", download=lambda: (known, reviewed | {"rpa analyze"}))
        self.assertEqual(code, 1)
        self.assertIn("uip rpa analyze", text)
        # A subcommand that UiPath can read later is new.
        self.assertEqual(self.run_main("--published", download=lambda: (known | {"context-grounding list"}, reviewed))[0], 1)

    def test_a_source_that_cannot_be_read_fails(self):
        self.assertEqual(self.run_main("--installed", walk=lambda: {"login"})[0], 2)
        for text in ("", "Usage: uip", "{}", document(), document("bad name!")):
            with self.assertRaises(ValueError):
                check.walk(lambda path: text)
        for catalog in ({}, {"verbs": ["rpa"]}, {"verbs": "rpa", "unwalkable_groups": []},
                        {"verbs": ["rpa analyze", "rpa $(x)"], "unwalkable_groups": []}):
            with self.assertRaises(ValueError):
                check.read_catalog(catalog)

    def test_help_runs_offline_and_with_help_only(self):
        with patch.object(check.shutil, "which", return_value="/bin/uip"), patch.object(check.subprocess, "run") as run:
            run.return_value.returncode, run.return_value.stdout = 0, "{}"
            check.run_help("rpa publish")
        self.assertEqual(run.call_args.args[0], ["/bin/uip", "rpa", "publish", "--help", "--output", "json"])
        self.assertEqual({name: run.call_args.kwargs["env"][name] for name in check.OFFLINE}, check.OFFLINE)


if __name__ == "__main__":
    unittest.main()
