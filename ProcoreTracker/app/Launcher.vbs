' Launcher.vbs - starts Procore Tracker without flashing a console window.
'   wscript.exe Launcher.vbs sync        (scheduled run)
'   wscript.exe Launcher.vbs manual      ("Sync now")
'   wscript.exe Launcher.vbs gui         (settings window)
'   wscript.exe Launcher.vbs dashboard   (open the dashboard)
Option Explicit
Dim sh, fso, dir, mode, ps, cmd
Set sh  = CreateObject("WScript.Shell")
Set fso = CreateObject("Scripting.FileSystemObject")
dir = fso.GetParentFolderName(WScript.ScriptFullName)

mode = "sync"
If WScript.Arguments.Count > 0 Then mode = LCase(WScript.Arguments(0))

ps = "powershell.exe -NoProfile -ExecutionPolicy Bypass -STA -WindowStyle Hidden -File "

Select Case mode
    Case "gui"
        cmd = ps & """" & dir & "\Settings-GUI.ps1"""
    Case "manual"
        cmd = ps & """" & dir & "\Sync-Engine.ps1"" -Manual"
    Case "dashboard"
        cmd = ps & """" & dir & "\Sync-Engine.ps1"" -OpenDashboard"
    Case Else
        cmd = ps & """" & dir & "\Sync-Engine.ps1"""
End Select

sh.Run cmd, 0, False
