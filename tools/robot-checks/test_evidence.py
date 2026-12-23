import json
import unittest

from evidence import verify_run


PRIVATE = "private-example"
CHECKPOINTS = [f"Checkpoint {i}" for i in range(1, 21)]
ATTACH = ("[SuperExtensions] Super attached on UiPath.Workflow "
          "(System.Activities 6.0.0.0, 6.0.0-20240401-07+abc123), .NET 8.0.34, "
          f"Microsoft Windows 10.0.26000 {PRIVATE}, Super.Extensions 2.0.0-probe.1+abc123. "
          "path=Provider binding=initial")
INVENTORY = ("[SuperExtensions] extension inventory: Super.RobotProbe.Observer "
             f"(Super.RobotProbe, Version=1.0.0.0, SHA-256={'A' * 64}), "
             "Super.AppInsights.Activities.AppInsightsActivityExtension "
             f"(Super.AppInsights.Activities, Version=2.0.0.0, SHA-256={'B' * 64})")
EVENTS = [f"[SuperExtensions] SuperProbe step={i} state={state}"
          for i in range(1, 21) for state in ("Executing", "Closed")]
WARNINGS = [f"[Super.Activities] Retry With Backoff will retry after attempt {step} "
            f"({reason}, exponential, delay {delay} ms)."
            for step, reason, delay in [(1, "exception", 1000), (2, "condition", 2000),
                                        (3, "condition", 4000), (4, "condition", 8000),
                                        (5, "condition", 10000), (1, "exception", 100)]]
ATTEMPTS = [f"Exponential attempt {step}" for step in range(1, 7)] + ["Retry checks passed"]


def response(**fields):
    return json.dumps({"Code": "Run", "Data": {"DebugState": "Completed", "Result": {}}, **fields}, indent=2)


def startup(inventory=INVENTORY):
    return (ATTACH + " status=Attached sinks=AppInsights sources=Asset,Project redactionId=super-v1 "
            + inventory.removeprefix("[SuperExtensions] ") + " [SUPER-D001]")


class EvidenceTests(unittest.TestCase):
    def rejected(self, kind, lines, stdout=None):
        with self.assertRaises(ValueError) as error:
            verify_run(kind, response() if stdout is None else stdout, "\n".join([PRIVATE, *lines]))
        self.assertNotIn(PRIVATE, str(error.exception))

    def test_cli_writes_log_lines_before_the_final_response(self):
        stream = "\ufeff[Trace] Preparing project\r\n"
        stream += "".join(f"[Information] {line}\r\n" for line in CHECKPOINTS)
        stream += "[Debug] Execution completed\r\n" + response(Result="Success")
        self.assertEqual(verify_run("Control", stream, f"[WARN] [{PRIVATE}] Tenant skipped"),
                         {"checkpoints": 20})

    def test_evidence_from_stderr_and_nested_messages_is_sanitized(self):
        logs = [{"Message": f"[INFO] [Process] [{PRIVATE}] {line}"} for line in CHECKPOINTS]
        data = {"DebugState": "Completed", "Result": {"Logs": logs}, "HasErrors": False}
        stderr = "\n".join([INVENTORY, ATTACH, *EVENTS])
        self.assertEqual(verify_run("Evidence", response(Data=data), stderr), {
            "checkpoints": 20, "executing": 20, "closed": 20, "path": "Provider", "binding": "initial",
            "workflowAssemblyVersion": "6.0.0.0", "workflowVersion": "6.0.0", "dotnetVersion": "8.0.34",
            "superVersion": "2.0.0", "observerVersion": "1.0.0.0", "observerSha256": "a" * 64,
            "appInsightsVersion": "2.0.0.0", "appInsightsSha256": "b" * 64,
        })

    def test_incomplete_or_failed_run_does_not_pass_even_with_all_checkpoints(self):
        completed = {"DebugState": "Completed", "Result": {}}
        cases = [
            "", "{}", "[" + PRIVATE + "]", "{" + PRIVATE, response() + response(),
            response(Code="RunStartRefused"), response(Result="Failure"), response(ErrorCode=PRIVATE),
            response(Data=None), response(Data={"DebugState": "Completed"}),
            response(Data=dict(completed, DebugState="Paused")), response(Data=dict(completed, Success=False)),
            response(Data=dict(completed, hasErrors=True)), response(Data=dict(completed, RobotRefusal={})),
            response(Data=dict(completed, Result={"Errors": [PRIVATE]})),
            response(Data=dict(completed, Logs=[{"Level": "Error", "Message": PRIVATE}])),
            response(Data=dict(completed, Status="Faulted")),
            response().replace('"DebugState":', '"DebugState":"Failed","DebugState":'),
        ]
        for i, stdout in enumerate(cases):
            with self.subTest(case=i):
                self.rejected("Control", CHECKPOINTS, stdout)
        self.rejected("Control", CHECKPOINTS + ["[ERROR] " + PRIVATE])
        self.rejected("Control", CHECKPOINTS[:-1], response(ProjectName="Checkpoint 20"))
        self.rejected(PRIVATE, CHECKPOINTS)

    def test_combined_startup_preserves_evidence_without_copying_new_fields(self):
        def verify(lines):
            return verify_run("Evidence", response(), "\n".join(CHECKPOINTS + EVENTS + lines))
        self.assertEqual(verify([ATTACH, INVENTORY]), verify([startup()]))
        for invalid in ([startup(), INVENTORY], [startup(), startup()],
                        [startup().replace("status=Attached", "status=Failed")],
                        [startup().replace("SUPER-D001", "SUPER-D002")],
                        [startup().replace("A" * 64, "unavailable")],
                        [startup().replace("Asset,Project", PRIVATE)],
                        [startup().replace("initial", "reload")], [startup() + PRIVATE]):
            self.rejected("Evidence", CHECKPOINTS + EVENTS + invalid)

    def test_checkpoint_markers_require_a_complete_ordered_sequence(self):
        for lines in (CHECKPOINTS[:-1], CHECKPOINTS[::-1], CHECKPOINTS + ["Checkpoint 1"],
                      CHECKPOINTS[:-1] + ["[INFO] ignored Checkpoint 20"],
                      CHECKPOINTS[:-1] + ["Checkpoint 20 " + PRIVATE],
                      CHECKPOINTS + [EVENTS[0]], CHECKPOINTS + [ATTACH], CHECKPOINTS + [WARNINGS[0]]):
            self.rejected("Control", lines)

    def test_evidence_requires_a_single_valid_attachment_and_both_extension_identities(self):
        for fields in ([ATTACH], [INVENTORY], [ATTACH, INVENTORY, ATTACH], [ATTACH, INVENTORY, INVENTORY],
                       [ATTACH.replace("Provider", "Reflection"), INVENTORY],
                       [ATTACH.replace("initial", "reload"), INVENTORY],
                       [ATTACH.replace("8.0.34", PRIVATE), INVENTORY],
                       [ATTACH.replace("6.0.0.0", "unknown"), INVENTORY],
                       [ATTACH, INVENTORY.replace("A" * 64, "unavailable")],
                       [ATTACH, INVENTORY.replace("Observer", "AnotherObserver")],
                       [ATTACH, INVENTORY.replace("AppInsightsActivityExtension", "Missing")],
                       [ATTACH, INVENTORY.replace("Version=2.0.0.0", "Version=" + PRIVATE)]):
            self.rejected("Evidence", CHECKPOINTS + EVENTS + fields)

    def test_wrong_state_incomplete_and_duplicate_callbacks_fail(self):
        for events in (EVENTS[:-1], EVENTS + [EVENTS[0]], EVENTS[::-1],
                       EVENTS[:-1] + [EVENTS[-1].replace("Closed", "Faulted")],
                       EVENTS[:-1] + [EVENTS[-1].replace("step=20", "step=19")]):
            self.rejected("Evidence", CHECKPOINTS + [ATTACH, INVENTORY] + events)

    def test_both_retry_scopes_must_have_exact_warnings_and_output(self):
        messages = [f"[Trace] {line}" for line in ATTEMPTS]
        warnings = [f"[Warning] {line}" for line in WARNINGS]
        self.assertEqual(verify_run("Retry", response(Logs=messages), "\n".join(warnings)),
                         {"attempts": 6, "retryWarnings": 6})
        for changed in (WARNINGS[:-1], WARNINGS + [WARNINGS[-1]],
                        [line.replace("10000 ms", "16000 ms") for line in WARNINGS],
                        [line.replace("condition", "exception") for line in WARNINGS]):
            self.rejected("Retry", ATTEMPTS + changed)
        for changed in (ATTEMPTS[1:], ATTEMPTS[:-1], ATTEMPTS + [ATTEMPTS[-1]], ATTEMPTS[::-1]):
            self.rejected("Retry", changed + WARNINGS)
