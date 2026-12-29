# Check a solution in a read-only CI job

Use [read-only-ci.sh](read-only-ci.sh) in a Linux job that can run Bash, find, jq and the installed PowerOps tool. The job needs no tenant, model, checkout write access, publishing token or network. Use a private temporary directory outside the input tree. Keep the tool and its trusted scripts separate from the untrusted checkout. Use a clean user profile, an absolute executable path and a trusted PATH. Disable shell tracing and debug logging. Do not expose the scratch directory as an artifact.

## Prepare the worker

Have the release owner verify the package digest and the tools revision before putting them on the worker. Keep the [input check](../../action/check-test-inputs.sh) and [JSON filter](../../action/test-results.jq) beside the example in their original repository structure. The commands below assume a read-only mount at `/opt/powerops` and a checkout at `/work/input`. Put the command in the worker's trusted job definition and make its exit code required.

```sh
bash /opt/powerops/source/docs/examples/read-only-ci.sh \
  /opt/powerops/bin/powerops \
  /work/input/solutions/Orders \
  /work/input/tests/flows
```

For a local exercise, supply the full path of a trusted installation as `POWEROPS` and run from the trusted PowerOps checkout.

```sh
input="$PWD/tests/fixtures/flowtests/skipped-body"
bash docs/examples/read-only-ci.sh "$POWEROPS" "$input" "$input"
```

The sample has one warning, no errors and three passing tests. Change an expectation in a disposable copy to see a failure. Point a test file at another file with a symbolic link to see an incomplete run. Keep the input immutable while a job is running.

## Interpret the result

| Exit | Decision | Response |
|---|---|---|
| 0 | No analysis errors, no coverage notes and every discovered case passed. | Review warnings. The result covers these files and simulated flows only. |
| 1 | Analysis found an error or a test failed, lacked a mock or was unsupported. | Reproduce privately. After an analysis error the example does not run tests. |
| 2 | Invalid invocation or missing inputs. | Check paths and the selected suite. |
| 3 | Unreadable, incomplete or inconsistent evidence. | Restore inputs and permissions. Repeat the checks from the beginning. |

Any other nonzero status also blocks the job. The script checks the v1 counts against the individual outcomes, checks the exit code and treats a coverage note as incomplete. The raw CLI exits can differ from this stricter acceptance decision. The example verifies the files presented to it. It cannot detect an omitted test that is absent from the checkout. Keep an independent list of required tests.

For private investigation run [analyze and test](../COMMANDS.md) on the same bytes. Flow reports can contain input and output values. Keep them and raw diagnostics private. This example does not publish annotations, call a provider API or perform deployment. A local smoke test of the script does not qualify a hosted CI service.
