import contextlib
import io
import json
import unittest
from unittest.mock import patch

import check_commands as check


def document(*names):
    return json.dumps({"Result": "Success", "Data": {"Subcommands": [{"Name": name} for name in names]}}) + "\nTypical workflow: ..."


real = check.walk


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
        table = check.load_table()
        found, unread = check.walk(table[0], lambda path: helps.get(path, "Usage: uip"))
        self.assertEqual(found, {"login", "login status", "rpa", "rpa analyze", "rpa publish", "rpa obliterate",
                                 "or", "orchestrator", "or jobs", "or jobs list", "or jobs evaporate"})
        self.assertEqual(check.missing(found, *table), ["or jobs evaporate", "rpa obliterate"])
        # A known command without subcommands can answer with text. A new one needs a class anyway.
        self.assertEqual(unread, {"or jobs evaporate", "rpa obliterate"})

    def test_a_partly_readable_walk_fails(self):
        helps = {
            "": document("login", "rpa", "or"),
            "login": document("status"),
            "rpa": document("analyze", "publish", "project"),
            "rpa project": document("migrate"),
            "rpa project migrate": document("analyze"),
            # This one runs on Windows only. The table says so.
            "rpa project migrate analyze": None,
            "or": document("jobs"),
            "or jobs": document("list"),
        }
        commands = check.load_table()[0]
        code, text = self.run_main("--installed", run_help=None, walk=lambda _: real(commands, lambda path: helps.get(path, "Usage: uip")))
        self.assertEqual(code, 0, text)
        for path, answer in (("or", None), ("or", "Usage: uip or"), ("or", document()), ("or jobs", None), ("rpa publish", None)):
            partial = {**helps, path: answer}
            self.assertEqual(real(commands, lambda name: partial.get(name, "Usage: uip"))[1], {path, "rpa project migrate analyze"})
            code, text = self.run_main("--installed", walk=lambda _: real(commands, lambda name: partial.get(name, "Usage: uip")))
            self.assertEqual(code, 1)
            self.assertIn("uip " + path, text)

    def test_a_new_command_or_alias_fails(self):
        known = {"login", "rpa", "rpa analyze", "rpa publish"}
        self.assertEqual(self.run_main("--installed", walk=lambda _: (known, set()))[0], 0)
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
        self.assertEqual(self.run_main("--installed", walk=lambda _: ({"login"}, set()))[0], 2)
        for text in (None, "", "Usage: uip", "{}", document(), document("bad name!")):
            with self.assertRaises(ValueError):
                check.walk(set(), lambda path: text)
        for catalog in ({}, {"verbs": ["rpa"]}, {"verbs": "rpa", "unwalkable_groups": []},
                        {"verbs": ["rpa analyze", "rpa $(x)"], "unwalkable_groups": []}):
            with self.assertRaises(ValueError):
                check.read_catalog(catalog)

    def test_help_runs_offline_and_with_help_only(self):
        with patch.object(check.shutil, "which", return_value="/bin/uip"), patch.object(check.subprocess, "run") as run:
            run.return_value.returncode, run.return_value.stdout = 0, "{}"
            self.assertEqual(check.run_help("rpa publish"), "{}")
            run.return_value.returncode = 1
            self.assertIsNone(check.run_help("rpa publish"))
        self.assertEqual(run.call_args.args[0], ["/bin/uip", "rpa", "publish", "--help", "--output", "json"])
        self.assertEqual({name: run.call_args.kwargs["env"][name] for name in check.OFFLINE}, check.OFFLINE)


if __name__ == "__main__":
    unittest.main()
