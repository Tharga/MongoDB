# Plan: Options collation (#196)

## Steps

- [~] 1. Tests: database tests for the four read paths, paging and the count; unit test for the conversion. Red
       first with the property added but not wired
- [ ] 2. Wire the collation through the four read paths, the two counts and the conversion
- [ ] 3. Version 2.24, README section (usage, index collation, what does not take it yet)
- [ ] 4. Verify: full suite, CI filter set, build warnings, `dotnet outdated`
- [ ] 5. Close-out

## Notes
