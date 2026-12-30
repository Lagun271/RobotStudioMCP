# When an add-in does not load

RobotStudio's log says how far the add-in got. Start with the add-in, wait about a minute, and read the log:

```
rsctl start --addin "C:\my-addin\bin\Debug\net10.0-windows\My.rsaddin"
rsctl log rs-1
```

The `.dll` must be in the same folder as the `.rsaddin` file.

## What the log says

| In the log | Meaning |
|---|---|
| `AddinAdded`, `AddinLoading`, `AddinLoaded` | The add-in loaded. |
| `An exception was thrown when invoking the AddIn entrypoint` between `AddinLoading` and `AddinLoaded` | The add-in did not start, even though `AddinLoaded` follows. The log does not say which exception it was. |
| Only `AddinAdded\|<name>\|PowerPac` | Normal for a PowerPac add-in: it waits until someone clicks Load. |
| `AddinAdded` but nothing more, and no error | Possibly a missing licence, see below. |

To see an exception from the entry point, call `AddinMain` from a small .NET 10 program that loads the `.dll`, or [attach a debugger](debugging.md).

## Licences

Look at `LicenseLevel=` and `LicenseFeatures=` in the header at the top of the log.

- **A feature named in the manifest.** If the `.rsaddin` file has `<LicenseFeature>` and that feature is not in `LicenseFeatures=`, the add-in never loads and no error is logged.
- **The Station API.** An add-in that uses the Station API needs a RobotStudio licence to load. The watchdog in this repo treats `LicenseLevel=Free` as not allowing add-ins to start. We have not tested this part, so take it as a lead, not a diagnosis.
