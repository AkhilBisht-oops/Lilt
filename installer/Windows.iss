#ifndef PublishDir
#error Use Build.ps1 with a clean Team A publish folder
#endif
[Setup]
AppId={{CA57DC17-858B-4628-982D-786BB733AF1F}
AppName={#ProductName}
AppVersion={#ReleaseVersion}
VersionInfoVersion={#ReleaseVersion}.0
DefaultDirName={localappdata}\Programs\{#ProductName}
DisableProgramGroupPage=yes
DisableDirPage=yes
UninstallDisplayIcon={app}\{#EntryExe}
OutputBaseFilename=Windows-x64-{#ReleaseVersion}-staging
ArchitecturesAllowed=x64os
ArchitecturesInstallIn64BitMode=x64os
MinVersion=10.0.22000
PrivilegesRequired=lowest
WizardStyle=modern
Compression=lzma2
SolidCompression=yes
CloseApplications=yes
RestartApplications=no
[Files]
Source: "{#PublishDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs
[Icons]
Name: "{userprograms}\{#ProductName}"; Filename: "{app}\{#EntryExe}"; WorkingDir: "{app}"
