"""Verify a single UiPath CLI run without copying Robot log text into CI evidence."""
import json
import re


_SUPER = "[SuperExtensions] "
_ATTACH = _SUPER + "Super attached on "
_INVENTORY = _SUPER + "extension inventory: "
_SOURCE = r"(?:Asset|Environment|Machine|Project|Workflow)"
_STARTUP = re.compile(
    r" status=Attached sinks=(?:none|AppInsights) "
    rf"sources=(?:none|{_SOURCE}(?:,{_SOURCE}){{0,4}}) "
    r"redactionId=[A-Za-z][A-Za-z0-9._-]{0,62} extension inventory: (.+) \[SUPER-D001\]"
)
_STEP = _SUPER + "SuperProbe "
_RETRY = "[Super.Activities] Retry With Backoff will retry after attempt "
_VERSION = r"[0-9]{1,8}(?:\.[0-9]{1,8}){2,3}"
_BUILD = r"(?:-[A-Za-z0-9.-]+)?(?:\+[A-Za-z0-9.-]+)?"
_FINGERPRINT = re.compile(
    re.escape(_ATTACH) + r"UiPath\.Workflow \(System\.Activities "
    rf"(?P<workflowAssemblyVersion>{_VERSION}), (?P<workflowVersion>{_VERSION}){_BUILD}\), "
    rf"\.NET (?P<dotnetVersion>{_VERSION}){_BUILD}, .+, "
    rf"Super\.Extensions (?P<superVersion>{_VERSION}){_BUILD}\. path=Provider binding=initial"
)
_EXTENSIONS = {
    "appInsights": ("Super.AppInsights.Activities", "AppInsightsActivityExtension"),
    "observer": ("Super.RobotProbe", "Observer"),
}
_PREFIX = re.compile(r"^\[(?!SuperExtensions\]|Super\.Activities\])([^]]+)\]\s*")
_ERROR_LEVELS = {"err", "error", "fatal", "critical"}
_LOG_FIELDS = {"message", "messages", "text", "log", "logs", "output", "logentries", "entries", "stdout", "stderr"}


def _messages(value, log_text=True):
    """CLI versions may wrap log lines in nested objects or arrays."""
    if isinstance(value, dict):
        for key, item in value.items():
            field = key.lower()
            if (field == "success" and item is not True
                    or field == "robotrefusal" and item is not None
                    or field in {"haserrors", "iserror", "error", "errors", "errormessage",
                                 "errorcode", "exception"} and item
                    or field == "status" and str(item).lower() in {"failed", "faulted", "canceled", "cancelled"}
                    or field in {"level", "loglevel"} and str(item).lower() in _ERROR_LEVELS):
                raise ValueError("The CLI or Robot reported an error.")
            # A project name, file path or other metadata is not a log entry.
            yield from _messages(item, field in _LOG_FIELDS)
    elif isinstance(value, list):
        for item in value:
            yield from _messages(item, log_text)
    elif log_text and isinstance(value, str):
        for line in value.splitlines():
            message = line.strip()
            # Preserve the product's marker after the CLI level and any category.
            while prefix := _PREFIX.match(message):
                if prefix[1].lower() in _ERROR_LEVELS:
                    raise ValueError("The CLI or Robot logged an error.")
                message = message[prefix.end():]
            yield message


def _unique_fields(pairs):
    record = dict(pairs)
    if len(record) != len(pairs):
        raise ValueError("Duplicate response field.")
    return record


def _read_run(stdout, stderr):
    # In 1.208.0 the Helm callbacks write [level] lines to stdout before
    # the final (potentially multiline) JSON response. Parse that response in
    # full so a second envelope or an incomplete result cannot pass.
    stdout = stdout.lstrip("\ufeff")
    start = re.search(r"(?m)^[ \t]*\{", stdout)
    if not start:
        raise ValueError("The CLI run response is missing.")
    try:
        run = json.loads(stdout[start.start():], object_pairs_hook=_unique_fields)
        messages = list(_messages([stdout[:start.start()], run, stderr]))
    except (ValueError, RecursionError):
        raise ValueError("The CLI run response is invalid.") from None
    data = run.get("Data")
    if (run.get("Code") != "Run" or run.get("Result", "Success") != "Success"
            or not isinstance(data, dict) or data.get("DebugState") != "Completed"
            or not isinstance(data.get("Result"), dict)):
        raise ValueError("The CLI did not report a completed workflow.")
    return messages


def _attachment(messages):
    fingerprints = [line for line in messages if line.startswith(_ATTACH)]
    if len(fingerprints) != 1 or not (runtime := _FINGERPRINT.match(fingerprints[0])):
        raise ValueError("Expected one initial provider attachment with a runtime fingerprint.")
    # Keep numeric version cores only. Omit the OS description and build metadata.
    evidence = dict(runtime.groupdict(), path="Provider", binding="initial")
    inventories = [line.removeprefix(_INVENTORY) for line in messages if line.startswith(_INVENTORY)]
    # Older packages logged the inventory separately. A new startup must carry it
    # inline, with the expected status and code. Never allow an arbitrary suffix.
    suffix = fingerprints[0][runtime.end():]
    if suffix:
        if not (startup := _STARTUP.fullmatch(suffix)):
            raise ValueError("Invalid Super startup fields.")
        inventories.append(startup[1])
    if len(inventories) != 1:
        raise ValueError("Expected one extension inventory.")
    entries = re.split(r"(?<=\)), ", inventories[0])
    if len(entries) != len(_EXTENSIONS):
        raise ValueError("Unexpected extension count.")
    for key, (assembly, name) in _EXTENSIONS.items():
        identity = re.escape(f"{assembly}.{name} ({assembly}, Version=")
        pattern = re.compile(identity + rf"({_VERSION}), SHA-256=([0-9A-Fa-f]{{64}})\)")
        match = next((m for entry in entries if (m := pattern.fullmatch(entry))), None)
        if not match:
            raise ValueError("An expected extension identity is missing or incomplete.")
        evidence[key + "Version"] = match[1]
        evidence[key + "Sha256"] = match[2].lower()
    return evidence


def verify_run(kind: str, stdout: str, stderr: str) -> dict:
    """Return only counts and validated runtime identities, or fail with a fixed message."""
    if kind not in ("Control", "Evidence", "Retry"):
        raise ValueError("Unknown workflow fixture.")
    messages = _read_run(stdout, stderr)
    steps = range(1, 21)
    checkpoints = [line for line in messages if line.startswith("Checkpoint ")]
    expected = [f"Checkpoint {step}" for step in steps] if kind != "Retry" else []
    if checkpoints != expected:
        raise ValueError("Unexpected checkpoint count or order.")

    events = [line for line in messages if line.startswith(_STEP)]
    if kind == "Evidence":
        if events != [f"{_STEP}step={step} state={state}" for step in steps for state in ("Executing", "Closed")]:
            raise ValueError("Unexpected activity sequence or state.")
    elif events or any(line.startswith((_ATTACH, _INVENTORY)) for line in messages):
        raise ValueError("Unexpected monitoring in a standalone workflow.")

    attempts = [line for line in messages if line.startswith(("Exponential attempt ", "Retry checks passed"))]
    warnings = [line for line in messages if line.startswith(_RETRY)]
    if kind == "Retry":
        if attempts != [f"Exponential attempt {step}" for step in range(1, 7)] + ["Retry checks passed"]:
            raise ValueError("Unexpected retry attempt sequence or missing final result.")
        # Five retries in the recovery scope and one in the typed Catch check.
        waits = [(1, "exception", 1000), (2, "condition", 2000), (3, "condition", 4000),
                 (4, "condition", 8000), (5, "condition", 10000), (1, "exception", 100)]
        if warnings != [f"{_RETRY}{step} ({reason}, exponential, delay {delay} ms)."
                        for step, reason, delay in waits]:
            raise ValueError("Unexpected retry count, reason or delay.")
        return {"attempts": 6, "retryWarnings": len(warnings)}
    if attempts or warnings:
        raise ValueError("Unexpected retry messages.")
    evidence = {"checkpoints": len(checkpoints)}
    if kind == "Evidence":
        evidence.update(_attachment(messages), executing=20, closed=20)
    return evidence
