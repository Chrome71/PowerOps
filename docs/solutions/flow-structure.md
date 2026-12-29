# A flow passed with a broken dependency in a skipped block

A successful run-status assertion could hide a missing action type, an invalid dependency in an inactive branch or a cycle after Terminate. The simulator read dependencies only when entering a block. Early termination also suppressed the check for remaining cycles. A static result was eligible before a missing type had been rejected.

The simulator now validates the action tree and resolves each block's dependency order once before applying mocks or trigger conditions. A loop reuses its order, with independent statuses for each iteration. Ready actions keep their order from the definition. Malformed structure stops the simulation as unsupported with no calls. Expression values, missing mocks and unsupported operations still depend on the path taken.

To check a similar change, run the malformed-definition and order cases in FlowSimulatorTests. Include skipped and active branches, an empty loop, a mock, a false trigger, termination before a cycle and a valid forward reference. Run CaptureTests and TestCommandTests as well. The ALM cancellation examples verify the record ID and value written, and an empty build environment must leave the delete action skipped.
