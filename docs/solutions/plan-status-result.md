# Why a successful status read can contain violations

The CLI uses exit 1 for a report with findings. When the report exists, MCP returns it with isError false. This keeps the structured evidence available. The error flag describes delivery of the report. A second, independent question is whether the signed body still matches and all prerequisites hold.

Withdrawing review.md from a signed plan reproduces the distinction. The signature still matches the body. The CLI reports one violation and the tool returns the same JSON. Restoring the review and editing the plan body then produces a changed signature. Both cases must halt a protected decision.

The regression in McpCommandTests reads both interfaces. Check the [report fields and actions](../USE-WITH-AGENTS.md#reading-a-status-report) before interpreting status. A fresh review and release authorization require their own evidence.
