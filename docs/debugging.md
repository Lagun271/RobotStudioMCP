# Debugging an add-in without Visual Studio

Start RobotStudio with `rsctl`, attach a .NET debugger to the pid it prints, and set the breakpoint before the add-in loads. The add-in needs no changes, not even to stop on the first line of `AddinMain`.

You need a Debug build with its `.pdb` file, and a debugger that can attach to a .NET 10 process. The steps below use [ClrVoyant](https://github.com/matejo-dev/ClrVoyant), an MCP server that lets Claude debug.

## Steps

Have the source file and the text of the line ready before you start, and send steps 2 to 4 right after each other: the add-in can load within ten seconds.

1. Start RobotStudio with the add-in. The first line has the pid and comes at once; the command then goes on until it has found the log.

   ```
   rsctl start --addin "C:\my-addin\bin\Debug\net10.0-windows\My.rsaddin"
   rs-1  pid 17440
   log C:\ProgramData\ABB\RobotStudio\UsageLogs\RobotStudio-....rslog
   ```

   Claude Code shows a command's output only when the command has ended. So run it in the background, read the pid from the first line, and wait until .NET has loaded in the process, all in one script:

   ```powershell
   $out = "$env:TEMP\rsctl-start.txt"
   Remove-Item $out -ErrorAction Ignore
   $start = Start-Process rsctl 'start --addin "C:\my-addin\bin\Debug\net10.0-windows\My.rsaddin"' -RedirectStandardOutput $out -WindowStyle Hidden -PassThru
   do {
     Start-Sleep -Milliseconds 50
     $ended = $start.HasExited
     $first = Get-Content $out -ErrorAction Ignore | Select-Object -First 1
   } until ($first -match 'pid (\d+)' -or $ended)
   if (-not ($first -match 'pid (\d+)')) { throw 'rsctl start failed. Run it directly to see why.' }

   $rs = Get-Process -Id $Matches[1]
   while (-not $rs.HasExited) {
     $rs.Refresh()
     try { if ($rs.Modules.ModuleName -contains 'coreclr.dll') { break } } catch { }  # not readable yet
     Start-Sleep -Milliseconds 100
   }
   $rs.Id
   ```

   With `--json` the first line is instead a JSON object with `pid`.

2. Attach: `debug_attach` with the pid. RobotStudio keeps running.
3. Set the breakpoint: `set_breakpoint` with `file` and `content`, the text of the line. It is reported as unverified until the add-in loads, and even after it has stopped there. It still works.
4. Wait for it: `wait_for_any_stop` with `timeoutMs`, for example 120000. Loading can take a while when the computer is short on memory.
5. Look around with `get_callstack`, `get_scopes` and `get_variables`, then let RobotStudio go on with `continue`.
6. End with `debug_stop`. **This closes RobotStudio**, so save the station first. `rsctl log rs-1` still works afterwards.

## Good to know

- To stop in startup code, attach before the add-in loads. In our runs add-ins began to load roughly 9 to 40 seconds after start. Code that runs later, such as button clicks, can be debugged by attaching at any time.
- To debug again, start a new RobotStudio. We found no way to detach with ClrVoyant 0.2.0 and leave RobotStudio running.

## What has been tried

With RobotStudio 2026.4 and ClrVoyant 0.2.0, attaching right after `rsctl start` stopped on the first line of `AddinMain` in both add-ins tried, one run each and without a station open:

| Add-in | Breakpoint set | Breakpoint hit |
|---|---|---|
| Small test add-in | 4.4 s after start | 10.6 s |
| Real add-in, 10 assemblies, computer short on memory | 7.1 s after start | 39.3 s |
