# Read exactly one test report with --slurp, --exit-status and --argjson exit N.
# Output only checked aggregate counts and outcomes. Discard all free text.
select(length == 1) | .[0]
| select(.schemaVersion == 1 and (.tests | type == "array" and length > 0))
| select(all(.tests[];
    (.file | type == "string" and length > 0) and (.flow | type == "string")
    and (.result | IN("passed","failed","unmocked","unsupported"))
    and (.assertions | type == "array" and all(.[]; .passed | type == "boolean"))
    and (.result != "passed" or all(.assertions[]; .passed))))
| select((.tests | unique_by(.file) | length) == (.tests | length))
| (reduce .tests[] as $test ({passed:0,failed:0,unmocked:0,unsupported:0}; .[$test.result] += 1)) as $counts
| select(.summary == $counts and (($exit == 0) == ($counts.passed == (.tests | length))))
| {counts:$counts, outcomes:[.tests[].result]}
