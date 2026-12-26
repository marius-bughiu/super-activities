"""Evaluate the Sigma rules in detections/sigma against sample events, without a SIEM.

Only the part of Sigma that these rules use. Everything else is an error, so a rule never passes by accident.
https://github.com/SigmaHQ/sigma-specification
"""
import datetime
import fnmatch
import json
import re
import subprocess

UNITS = {"s": 1, "m": 60, "h": 3600, "d": 86400}


def load(path):
    """The documents of one YAML file. Needs yq v4, which GitHub's Ubuntu image contains."""
    result = subprocess.run(["yq", "eval-all", "-o=json", "-I=0", "[.]", str(path)], check=True, capture_output=True, text=True)
    return json.loads(result.stdout)


def check(selection):
    """Refuse a selection that the evaluator does not support, whether an event reaches that part or not."""
    if not isinstance(selection, dict) or not selection:
        raise ValueError("A selection must be a map of fields.")
    for field, expected in selection.items():
        if "|" in field:
            raise ValueError(f"The evaluator does not support modifiers: {field}")
        choices = expected if isinstance(expected, list) else [expected]
        if not choices or not all(isinstance(choice, (str, int)) for choice in choices):
            raise ValueError(f"The evaluator does not support this value: {expected!r}")
        for choice in choices:
            if isinstance(choice, str) and re.search(r"[\\\[]", choice):
                raise ValueError(f"The evaluator does not support this text: {choice}")


def value_matches(expected, actual):
    if isinstance(expected, bool) or isinstance(actual, bool):
        return expected is actual
    if isinstance(expected, str):
        # Sigma compares text without case. * and ? are wildcards.
        return isinstance(actual, str) and fnmatch.fnmatchcase(actual.lower(), expected.lower())
    return expected == actual


def selection_matches(selection, event):
    for field, expected in selection.items():
        choices = expected if isinstance(expected, list) else [expected]
        if field not in event or not any(value_matches(choice, event[field]) for choice in choices):
            return False
    return True


def matches(rule, event):
    """Whether one event matches a rule without a correlation."""
    detection = dict(rule["detection"])
    condition = detection.pop("condition")
    for selection in detection.values():
        check(selection)
    results = {name: selection_matches(selection, event) for name, selection in detection.items()}
    tokens = re.findall(r"[()]|[\w*]+", condition)
    if "".join(tokens) != re.sub(r"\s", "", condition):
        raise ValueError(f"The evaluator does not support this condition: {condition}")

    def alternative():
        found = conjunction()
        while tokens and tokens[0] == "or":
            tokens.pop(0)
            found = conjunction() or found
        return found

    def conjunction():
        found = term()
        while tokens and tokens[0] == "and":
            tokens.pop(0)
            found = term() and found
        return found

    def term():
        if not tokens:
            raise ValueError(f"The condition is incomplete: {condition}")
        token = tokens.pop(0)
        if token == "not":
            return not term()
        if token == "(":
            found = alternative()
            if not tokens or tokens.pop(0) != ")":
                raise ValueError(f"A parenthesis is missing: {condition}")
            return found
        if token in ("1", "all") and tokens and tokens[0] == "of":
            tokens.pop(0)
            pattern = tokens.pop(0)
            chosen = [result for name, result in results.items() if fnmatch.fnmatchcase(name, pattern)]
            if not chosen:
                raise ValueError(f"No selection has the name {pattern}.")
            return any(chosen) if token == "1" else all(chosen)
        if token not in results:
            raise ValueError(f"No selection has the name {token}.")
        return results[token]

    found = alternative()
    if tokens:
        raise ValueError(f"The condition has a rest: {' '.join(tokens)}")
    return found


def time_of(event):
    text = event["io.github.marius_bughiu.super.security.time"]
    return datetime.datetime.strptime(text[:26], "%Y-%m-%dT%H:%M:%S.%f").timestamp()


def alerts(documents, events):
    """The events that match a rule, or the groups that match a correlation."""
    rule = documents[0]
    if "correlation" not in rule:
        if len(documents) != 1:
            raise ValueError("Several rules in one file need a correlation.")
        return [event for event in events if matches(rule, event)]
    correlation = rule["correlation"]
    base = {document["name"]: document for document in documents[1:]}
    if correlation["type"] != "value_count" or set(correlation["rules"]) != set(base) or len(base) != 1:
        raise ValueError("The evaluator supports only value_count over the rule in the same file.")
    condition = dict(correlation["condition"])
    field, least = condition.pop("field"), condition.pop("gte")
    if condition:
        raise ValueError(f"The evaluator supports only gte: {condition}")
    span = int(correlation["timespan"][:-1]) * UNITS[correlation["timespan"][-1]]
    groups, found = {}, []
    for event in sorted((event for event in events if matches(base[correlation["rules"][0]], event)), key=time_of):
        key = tuple(event.get(name) for name in correlation["group-by"])
        if None in key or field not in event:
            continue
        group = groups.setdefault(key, [])
        group.append((time_of(event), event[field]))
        recent = {value for time, value in group if time > time_of(event) - span}
        if len(recent) >= least and key not in found:
            found.append(key)
    return found
