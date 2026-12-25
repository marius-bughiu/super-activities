# M.Super.Guardrails.Activities

Four activities that check text before a workflow sends it to a language model, and check the answer before the
workflow uses it. They work inside the job without a model.

## Destinations

None. The package has no network code. A project can add its own
[second classifier](../guardrails.md#use-a-second-classifier). That code receives the full text and can send it
anywhere, so review it separately. Super ships none.

## Data

For each check one `ai.guardrail` record goes to the sinks in the project, such as
[Application Insights](M.Super.AppInsights.Activities.md#records-from-other-packages):

- the activity, the verdict, the score and the names of the rules that matched
- the length and SHA-256 of the input and, if there is one, of the output

The [record](../guardrails.md#decision-records) never contains the text. Someone who can guess a short text can check
the guess against its hash.

## Local files

None.

## Secrets

None. Do not put secrets into a prompt. These activities do not look for them.

## Permissions

None beyond those of the job.

## Cryptography

SHA-256 for the hashes in the record. Random numbers for the marker around untrusted text.

## When it fails

**Check Output Policy** fails closed. A missing or invalid policy, or a job with `SUPER_DISABLED=true`, returns
`Allowed = False`. If the second classifier throws or returns an invalid score, the text is flagged.

A verdict never stops the workflow. The author must check the result and decide. Missing text raises an error, and so does text
that **Wrap Untrusted Text** or **Sanitize Markup** cannot process. Screening finds known patterns and
[can miss an attack](../guardrails.md#what-screening-detects).
