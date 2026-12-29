# A recorded plugin could belong to a different release

The offline diagnostic reported every listed PowerOps plugin as healthy. A blank version, older installation or stale project scope could appear alongside a different CLI release. Meanwhile, the installation prompt treated a missing live tool as a broken offline installation.

Compare the recorded versions with the CLI release number before its build suffix. Report a mismatch across any recorded scope and keep an unusable record unchecked. The record cannot verify the bytes, activation or active project. Check the skill folders separately against the matching trusted release and investigate any extra files privately.

Use `DoctorCommandTests` with an empty profile, fake executables, matching and conflicting records. Check the sample with optional tools absent and verify that offline doctor did not launch them. Preserve the missing-tool diagnostic even though the sample runs without them.
