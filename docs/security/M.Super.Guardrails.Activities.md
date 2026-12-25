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

The activities need none. Do not put secrets into a prompt, because no activity looks for them there.

**Check Output Policy** looks for sensitive values in the answer: several formats of credentials, email addresses, payment cards and
IBANs. `secretPatterns` in the [policy](../guardrails.md#set-the-output-policy) adds your own. A match blocks the answer with
`output.sensitive`. A secret in another format passes.

## Permissions

None beyond those of the job.

## Cryptography

SHA-256 for the hashes in the record. Random numbers for the marker around untrusted text.

## When it fails

**Check Output Policy** fails closed. A policy that is invalid or cannot be read, or a job with `SUPER_DISABLED=true`, returns
`Allowed = False`. **A policy that is missing or blank is no error.** The [defaults](../guardrails.md#set-the-output-policy)
then apply. They block links, sensitive values and answers above 8,192 characters, and allow other text.

If the second classifier throws or returns an invalid score, the text is flagged.

A verdict never stops the workflow. The author must check the result and decide. Missing text raises an error, and so does text
that **Wrap Untrusted Text** or **Sanitize Markup** cannot process. Screening finds known patterns and
[can miss an attack](../guardrails.md#what-screening-detects).
