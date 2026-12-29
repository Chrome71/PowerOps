# A matching version did not prove which environment answered

The deployment reader checked the display name and plan before import. A second read could report matching solution versions for a different environment ID, or supply two rows for the same solution. A missing snapshot was treated as evidence that the solution was absent. A lost process response could also discard the record of earlier imports.

Validate the requested ID before requesting a token. Require one snapshot for every requested solution and bind the second read to the original import ID. Keep rows with a completed process separate from observed versions. Mark a lost result unknown, stop and preserve earlier rows. If the report path changes to a link or directory, leave it untouched and give only the ordered states in the diagnostic. Never print arbitrary exception or subprocess text as recovery advice.

Run the injected cases with `dotnet test --project tests/PowerOps.Cli.Tests --filter-class PowerOps.Cli.Tests.RecoveryCommandTests`. An explicit negative snapshot remains a mismatch. No data from the wrong environment may be accepted, even if the friendly name and every version match.
