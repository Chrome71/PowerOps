# Testing paths with spaces

A temporary folder containing a space exposed two independent test assumptions.

- The Action and release workflow stubs joined arguments with spaces. A matching expression using a non-whitespace token then rejected a correctly quoted output path. Record each argument followed by a NUL byte and compare the actual argument list, including each complete path. Use a temporary output directory with spaces even when the system temporary root is short.
- The MCP import hook accepts a restricted literal path. Injecting the system temporary directory into a parser fixture sometimes made that input invalid. Use a stable absolute path for parser-only examples. For a real temporary ZIP, assert the documented refusal with no target reads or subprocess calls when the path contains a space. Keep the quoted CLI example and the supported MCP paths as positive controls.

On Linux, run the same built test assemblies with an existing short directory, a directory with spaces, and a Unicode directory as TMPDIR. Run from a checkout whose name contains a space. On Windows set both TEMP and TMP to each directory and include the Windows-only tests. A refusal must check the exit code, message and lack of side effects. Do not convert it to a skip.
