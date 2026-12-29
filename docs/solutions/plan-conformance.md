# When plan checks have too little evidence

## Ambiguous roles

The XML and YAML readers already selected the first role per ID. That hid other definitions before the conformance check saw them. Checking all same-named roles could also pass when it was impossible to identify the intended role. The app reader discarded role entries with no ID.

Keep the original selected roles for other consumers. Preserve conflicts and missing mapping information for conformance. Resolve each selector by name, ID or the plan's ID token before deciding access. Withhold the affected conclusion when more than one identity remains possible. Test both orders, case changes, managed siblings and an unrelated extra grant.

## Incomplete report comparisons

A solution manifest skips linked files. Comparing its digest alone could mark a partial read current. Pass a link collection into the read and leave freshness unknown if any links were skipped. A plan can only suggest completion when both solution reports cover the current plan and the same fully compared build and list no open High findings. Check a hashless report, an unreadable input, a link within the solution and an independently changed solution.

Use ContractRoleTests, PlanContractTests, PlanCheckerTests and PlanCommandTests for the focused checks. Keep the coverage and behavior tests separate. An existing flow-test file can contain a failing assertion.

## A valid draft without a comparison

The initial contract contains only schemaVersion. With no requirements, the component loop produced neither a finding nor a coverage gap, which used to report conformance. Recording a decision or signing a plan could leave that placeholder intact.

Keep the starter contract valid for authoring. Report a gap until at least one requirement can compare the solution. A clause forbidding all additional roles or flows is a real restriction even with an empty list. A variable with required set to false and no vault requirement adds no check. Keep tamper findings, unreadable input errors and skipped links visible. The regression cases use the Core evaluator, CLI and local MCP server.

## Concurrent editing from an isolated Linux process

A path-derived named mutex failed when the CLI could not use a home or session directory. Two writers with different runtime directories could also both initialize one draft, each reporting success. Sharing a desktop profile with an offline client would introduce unrelated account state.

On Linux the CLI locks the plan directory using flock. The directory stays in place when SafeWrite replaces either file. Initialization validates its draft before creating the directory, then repeats the destination checks under the lock. A log update or sign-off reads the current files after obtaining the same lock. A failed lock refuses the change. A writer exiting releases the directory handle. No sidecar file is needed.

Use PlanWriterTests and PlanContractTests. For a process-level check, give two sessions separate private runtime directories and the same local destination. Only one initializer without force may succeed. Both independent decision entries must survive. A private sign-off must also work without a home or desktop session. All cooperating writers must use this version. A different editor can ignore advisory locks.
