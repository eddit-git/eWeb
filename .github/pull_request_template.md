## Summary

Describe the changes in this pull request and why they are needed.

## Related Issue

Closes #(issue)

## Verification

- [ ] `dotnet build eWeb.sln -c Release -p:Platform=x64` succeeds with 0 warnings and 0 errors
- [ ] `dotnet test tests\eWeb.Tests\eWeb.Tests.csproj -c Release -p:Platform=x64` passes
- [ ] Tested manually on Windows 10/11 (x64)
