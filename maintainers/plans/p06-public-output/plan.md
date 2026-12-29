# P06 · Keep private test inputs out of Action output

Tier M on the maintained release line. The initial run on the released CLI printed both the supplied and expected private markers in a job summary and an annotation. The detailed local test format is needed for diagnosis. Redaction of analysis and diff does not sanitize test output.

1. Use one private JSON test run for the default public path. Publish only derived counts, case positions and known outcomes. Do not publish input paths, messages, evaluated values, the process streams or parser errors. Keep detailed output only when the existing redact input is explicitly false, and document the disclosure.
2. Ensure a missing, malformed, empty, contradictory or unknown default test report cannot record success. Keep terminal CLI codes and the existing final step responsible for the job decision. Preserve the explicit full-detail path and its workflow escaping. Never let a missing success report count as evidence.
3. Keep upstream raw diagnostic text out of planning and import logs even if runner debugging is enabled. The released CLI may still forward it.
4. Check both a real CLI failure and public and detailed script tests, including reasons, no output, cancellation, unsupported results and hostile values. Exercise P5 and the maintained package. No new permission, dependency, external API, release or deployment is involved. The GitHub Action row was checked in the ecosystem register. The shell tests run locally.
