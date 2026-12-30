# Debugging an add-in without Visual Studio

Start RobotStudio with `rsctl`, attach a .NET debugger to the pid it prints, and set the breakpoint before the add-in loads. The add-in needs no changes, not even to stop on the first line of `AddinMain`.

You need a Debug build with its `.pdb` file, and a debugger that can attach to a .NET 10 process. The steps below use [ClrVoyant](https://github.com/matejo-dev/ClrVoyant), an MCP server that lets Claude debug.

## Steps

1. Start RobotStudio with the add-in. The first line has the pid and comes at once; the command then goes on until it has found the log.

   ```
   rsctl start --addin "C:\my-addin\bin\Debug\net10.0-windows\My.rsaddin"
   rs-1  pid 17440
   log C:\ProgramData\ABB\RobotStudio\UsageLogs\RobotStudio-....rslog
   ```

   A script should act on the first line without waiting for the command to end. Don't use `--json` here, since it answers only at the end.

2. Wait until .NET has loaded in the process:

   ```powershell
   $rsPid = 17440
   $rs = Get-Process -Id $rsPid
   while (-not $rs.HasExited) {
     $rs.Refresh()
     try { if ($rs.Modules.ModuleName -contains 'coreclr.dll') { break } } catch { }  # not readable yet
     Start-Sleep -Milliseconds 100
   }
   ```

3. Attach: `debug_attach` with the pid. RobotStudio keeps running.
4. Set the breakpoint: `set_breakpoint` with `file` and `content`, the text of the line. It is reported as unverified until the add-in loads, and even after it has stopped there. It still works.
5. Wait for it: `wait_for_any_stop` with `timeoutMs`, for example 50000.
6. Look around with `get_callstack`, `get_scopes` and `get_variables`, then let RobotStudio go on with `continue`.
7. End with `debug_stop`. **This closes RobotStudio**, so save the station first. `rsctl log rs-1` still works afterwards.

## Good to know

- To stop in startup code, attach before the add-in loads. In our runs add-ins loaded roughly 9 to 21 seconds after start. Code that runs later, such as button clicks, can be debugged by attaching at any time.
- To debug again, start a new RobotStudio. We found no way to detach with ClrVoyant 0.2.0 and leave RobotStudio running.

## What has been tried

With RobotStudio 2026.4 and ClrVoyant 0.2.0, attaching early stopped on the first line of `AddinMain`, once, in one small add-in. RobotStudio was then started directly, not with `rsctl start`; that combination has not been tried yet.
