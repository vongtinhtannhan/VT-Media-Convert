; VT Media Convert - Inno Setup script (installer + chế độ Portable)
; Tác giả: Vong Tình Tán Nhân - VPP Đặng Ngoan (http://vppdangngoan.shop/)
; Build: installer\build_installer.ps1 (publish self-contained -> publish\portable, rồi biên dịch script này)
; Dòng lệnh: Setup.exe /PORTABLE=1 chọn sẵn chế độ Portable; /SILENT /PORTABLE=1 /DIR="D:\VTMC" cài Portable im lặng.

#define MyAppName "VT Media Convert"
#define MyAppVersion "1.0.32"
#define MyAppPublisher "VPP Đặng Ngoan"
#define MyAppAuthor "Vong Tình Tán Nhân"
#define MyAppURL "http://vppdangngoan.shop/"
#define MyAppExeName "VTMediaConvert.exe"
#define MyGuideFile "docs\HUONG_DAN_GIOI_THIEU_VT_MEDIA_CONVERT.html"

[Setup]
AppId={{B7E4A7DD-7B9B-4B0A-9B9D-7AFD1C5E2B41}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppVerName={#MyAppName} {#MyAppVersion}
AppPublisher={#MyAppPublisher}
AppPublisherURL={#MyAppURL}
AppSupportURL={#MyAppURL}
AppUpdatesURL={#MyAppURL}
AppCopyright=© {#MyAppPublisher} - Tác giả {#MyAppAuthor}
VersionInfoVersion={#MyAppVersion}.0
VersionInfoCompany={#MyAppPublisher}
VersionInfoDescription={#MyAppName} Installer
VersionInfoProductName={#MyAppName}
VersionInfoProductVersion={#MyAppVersion}
DefaultDirName={autopf}\VT Media Convert
DefaultGroupName={#MyAppName}
OutputDir=dist\installer
OutputBaseFilename=VTMediaConvert-Setup-{#MyAppVersion}-win-x64
SetupIconFile=Assets\vt-media-convert.ico
UninstallDisplayIcon={app}\{#MyAppExeName}
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
PrivilegesRequired=admin
PrivilegesRequiredOverridesAllowed=dialog commandline
Compression=lzma2/max
SolidCompression=yes
; Cache plugin LibVLC (plugins.dat) so khớp thời gian sửa tệp: lưu theo UTC để đúng ở mọi múi giờ.
TimeStampsInUTC=yes
WizardStyle=modern
DisableProgramGroupPage=yes
; Chế độ Portable: không tạo gỡ cài đặt / mục Add-Remove Programs.
Uninstallable=not IsPortable
CreateUninstallRegKey=not IsPortable

[Languages]
Name: "vietnamese"; MessagesFile: "installer\Vietnamese.isl"
Name: "english"; MessagesFile: "compiler:Default.isl"

[CustomMessages]
vietnamese.ModeTitle=Chế độ cài đặt
vietnamese.ModeSubtitle=Chọn cách bạn muốn cài đặt VT Media Convert.
vietnamese.ModeStandard=Cài đặt đầy đủ (khuyên dùng): tạo shortcut, mục gỡ cài đặt trong Windows
vietnamese.ModePortable=Bản Portable: chỉ chép tệp vào thư mục bạn chọn, không tạo shortcut, không ghi mục gỡ cài đặt (có thể chép sang USB / máy khác)
vietnamese.ModeNote=Lưu ý: ở cả hai chế độ, thiết lập và log của ứng dụng vẫn nằm trong %LOCALAPPDATA%\VTMediaConvert.
vietnamese.TaskDesktop=Tạo shortcut ngoài Desktop
vietnamese.TaskGroup=Shortcut bổ sung:
vietnamese.TaskContextMenu=Thêm "Chuyển đổi bằng VT Media Convert" vào menu chuột phải của tệp và thư mục
vietnamese.ContextMenu=Chuyển đổi bằng VT Media Convert
vietnamese.IconUninstall=Gỡ cài đặt
vietnamese.IconGuide=Hướng dẫn sử dụng
vietnamese.RunGuide=Mở giới thiệu và hướng dẫn sử dụng VT Media Convert
vietnamese.RunApp=Khởi chạy {#MyAppName}
vietnamese.PortableDir=VT Media Convert Portable
english.ModeTitle=Installation mode
english.ModeSubtitle=Choose how to install VT Media Convert.
english.ModeStandard=Full installation (recommended): shortcuts and an uninstall entry in Windows
english.ModePortable=Portable: copy files to the folder you choose, no shortcuts and no uninstall entry (can be moved to USB / another PC)
english.ModeNote=Note: in both modes, app settings and logs are still stored in %LOCALAPPDATA%\VTMediaConvert.
english.TaskDesktop=Create a Desktop shortcut
english.TaskGroup=Additional shortcuts:
english.TaskContextMenu=Add "Convert with VT Media Convert" to the right-click menu of files and folders
english.ContextMenu=Convert with VT Media Convert
english.IconUninstall=Uninstall
english.IconGuide=User guide
english.RunGuide=Open the VT Media Convert introduction and user guide
english.RunApp=Launch {#MyAppName}
english.PortableDir=VT Media Convert Portable

[Tasks]
Name: "desktopicon"; Description: "{cm:TaskDesktop}"; GroupDescription: "{cm:TaskGroup}"; Flags: unchecked; Check: not IsPortable
Name: "contextmenu"; Description: "{cm:TaskContextMenu}"; GroupDescription: "{cm:TaskGroup}"; Check: not IsPortable

[Files]
Source: "publish\portable\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\{#MyAppName}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; Check: not IsPortable
Name: "{autoprograms}\{#MyAppName}\{cm:IconGuide}"; Filename: "{app}\{#MyGuideFile}"; Check: not IsPortable
Name: "{autoprograms}\{#MyAppName}\{cm:IconUninstall}"; Filename: "{uninstallexe}"; Check: not IsPortable
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; Tasks: desktopicon

[Registry]
; Menu chuột phải "Chuyển đổi bằng VT Media Convert" (Windows 11: nằm trong "Show more options").
; Gỡ cài đặt sẽ xóa các khóa này (uninsdeletekey).
Root: HKA; Subkey: "Software\Classes\SystemFileAssociations\.flac\shell\VTMediaConvert"; ValueType: string; ValueName: ""; ValueData: "{cm:ContextMenu}"; Flags: uninsdeletekey; Tasks: contextmenu; Check: not IsPortable
Root: HKA; Subkey: "Software\Classes\SystemFileAssociations\.flac\shell\VTMediaConvert"; ValueType: string; ValueName: "Icon"; ValueData: "{app}\{#MyAppExeName}"; Tasks: contextmenu; Check: not IsPortable
Root: HKA; Subkey: "Software\Classes\SystemFileAssociations\.flac\shell\VTMediaConvert"; ValueType: string; ValueName: "MultiSelectModel"; ValueData: "Player"; Tasks: contextmenu; Check: not IsPortable
Root: HKA; Subkey: "Software\Classes\SystemFileAssociations\.flac\shell\VTMediaConvert\command"; ValueType: string; ValueName: ""; ValueData: """{app}\{#MyAppExeName}"" ""%1"""; Tasks: contextmenu; Check: not IsPortable
Root: HKA; Subkey: "Software\Classes\SystemFileAssociations\.wav\shell\VTMediaConvert"; ValueType: string; ValueName: ""; ValueData: "{cm:ContextMenu}"; Flags: uninsdeletekey; Tasks: contextmenu; Check: not IsPortable
Root: HKA; Subkey: "Software\Classes\SystemFileAssociations\.wav\shell\VTMediaConvert"; ValueType: string; ValueName: "Icon"; ValueData: "{app}\{#MyAppExeName}"; Tasks: contextmenu; Check: not IsPortable
Root: HKA; Subkey: "Software\Classes\SystemFileAssociations\.wav\shell\VTMediaConvert"; ValueType: string; ValueName: "MultiSelectModel"; ValueData: "Player"; Tasks: contextmenu; Check: not IsPortable
Root: HKA; Subkey: "Software\Classes\SystemFileAssociations\.wav\shell\VTMediaConvert\command"; ValueType: string; ValueName: ""; ValueData: """{app}\{#MyAppExeName}"" ""%1"""; Tasks: contextmenu; Check: not IsPortable
Root: HKA; Subkey: "Software\Classes\SystemFileAssociations\.wave\shell\VTMediaConvert"; ValueType: string; ValueName: ""; ValueData: "{cm:ContextMenu}"; Flags: uninsdeletekey; Tasks: contextmenu; Check: not IsPortable
Root: HKA; Subkey: "Software\Classes\SystemFileAssociations\.wave\shell\VTMediaConvert"; ValueType: string; ValueName: "Icon"; ValueData: "{app}\{#MyAppExeName}"; Tasks: contextmenu; Check: not IsPortable
Root: HKA; Subkey: "Software\Classes\SystemFileAssociations\.wave\shell\VTMediaConvert"; ValueType: string; ValueName: "MultiSelectModel"; ValueData: "Player"; Tasks: contextmenu; Check: not IsPortable
Root: HKA; Subkey: "Software\Classes\SystemFileAssociations\.wave\shell\VTMediaConvert\command"; ValueType: string; ValueName: ""; ValueData: """{app}\{#MyAppExeName}"" ""%1"""; Tasks: contextmenu; Check: not IsPortable
Root: HKA; Subkey: "Software\Classes\SystemFileAssociations\.aiff\shell\VTMediaConvert"; ValueType: string; ValueName: ""; ValueData: "{cm:ContextMenu}"; Flags: uninsdeletekey; Tasks: contextmenu; Check: not IsPortable
Root: HKA; Subkey: "Software\Classes\SystemFileAssociations\.aiff\shell\VTMediaConvert"; ValueType: string; ValueName: "Icon"; ValueData: "{app}\{#MyAppExeName}"; Tasks: contextmenu; Check: not IsPortable
Root: HKA; Subkey: "Software\Classes\SystemFileAssociations\.aiff\shell\VTMediaConvert"; ValueType: string; ValueName: "MultiSelectModel"; ValueData: "Player"; Tasks: contextmenu; Check: not IsPortable
Root: HKA; Subkey: "Software\Classes\SystemFileAssociations\.aiff\shell\VTMediaConvert\command"; ValueType: string; ValueName: ""; ValueData: """{app}\{#MyAppExeName}"" ""%1"""; Tasks: contextmenu; Check: not IsPortable
Root: HKA; Subkey: "Software\Classes\SystemFileAssociations\.aif\shell\VTMediaConvert"; ValueType: string; ValueName: ""; ValueData: "{cm:ContextMenu}"; Flags: uninsdeletekey; Tasks: contextmenu; Check: not IsPortable
Root: HKA; Subkey: "Software\Classes\SystemFileAssociations\.aif\shell\VTMediaConvert"; ValueType: string; ValueName: "Icon"; ValueData: "{app}\{#MyAppExeName}"; Tasks: contextmenu; Check: not IsPortable
Root: HKA; Subkey: "Software\Classes\SystemFileAssociations\.aif\shell\VTMediaConvert"; ValueType: string; ValueName: "MultiSelectModel"; ValueData: "Player"; Tasks: contextmenu; Check: not IsPortable
Root: HKA; Subkey: "Software\Classes\SystemFileAssociations\.aif\shell\VTMediaConvert\command"; ValueType: string; ValueName: ""; ValueData: """{app}\{#MyAppExeName}"" ""%1"""; Tasks: contextmenu; Check: not IsPortable
Root: HKA; Subkey: "Software\Classes\SystemFileAssociations\.dsf\shell\VTMediaConvert"; ValueType: string; ValueName: ""; ValueData: "{cm:ContextMenu}"; Flags: uninsdeletekey; Tasks: contextmenu; Check: not IsPortable
Root: HKA; Subkey: "Software\Classes\SystemFileAssociations\.dsf\shell\VTMediaConvert"; ValueType: string; ValueName: "Icon"; ValueData: "{app}\{#MyAppExeName}"; Tasks: contextmenu; Check: not IsPortable
Root: HKA; Subkey: "Software\Classes\SystemFileAssociations\.dsf\shell\VTMediaConvert"; ValueType: string; ValueName: "MultiSelectModel"; ValueData: "Player"; Tasks: contextmenu; Check: not IsPortable
Root: HKA; Subkey: "Software\Classes\SystemFileAssociations\.dsf\shell\VTMediaConvert\command"; ValueType: string; ValueName: ""; ValueData: """{app}\{#MyAppExeName}"" ""%1"""; Tasks: contextmenu; Check: not IsPortable
Root: HKA; Subkey: "Software\Classes\SystemFileAssociations\.dff\shell\VTMediaConvert"; ValueType: string; ValueName: ""; ValueData: "{cm:ContextMenu}"; Flags: uninsdeletekey; Tasks: contextmenu; Check: not IsPortable
Root: HKA; Subkey: "Software\Classes\SystemFileAssociations\.dff\shell\VTMediaConvert"; ValueType: string; ValueName: "Icon"; ValueData: "{app}\{#MyAppExeName}"; Tasks: contextmenu; Check: not IsPortable
Root: HKA; Subkey: "Software\Classes\SystemFileAssociations\.dff\shell\VTMediaConvert"; ValueType: string; ValueName: "MultiSelectModel"; ValueData: "Player"; Tasks: contextmenu; Check: not IsPortable
Root: HKA; Subkey: "Software\Classes\SystemFileAssociations\.dff\shell\VTMediaConvert\command"; ValueType: string; ValueName: ""; ValueData: """{app}\{#MyAppExeName}"" ""%1"""; Tasks: contextmenu; Check: not IsPortable
Root: HKA; Subkey: "Software\Classes\SystemFileAssociations\.ape\shell\VTMediaConvert"; ValueType: string; ValueName: ""; ValueData: "{cm:ContextMenu}"; Flags: uninsdeletekey; Tasks: contextmenu; Check: not IsPortable
Root: HKA; Subkey: "Software\Classes\SystemFileAssociations\.ape\shell\VTMediaConvert"; ValueType: string; ValueName: "Icon"; ValueData: "{app}\{#MyAppExeName}"; Tasks: contextmenu; Check: not IsPortable
Root: HKA; Subkey: "Software\Classes\SystemFileAssociations\.ape\shell\VTMediaConvert"; ValueType: string; ValueName: "MultiSelectModel"; ValueData: "Player"; Tasks: contextmenu; Check: not IsPortable
Root: HKA; Subkey: "Software\Classes\SystemFileAssociations\.ape\shell\VTMediaConvert\command"; ValueType: string; ValueName: ""; ValueData: """{app}\{#MyAppExeName}"" ""%1"""; Tasks: contextmenu; Check: not IsPortable
Root: HKA; Subkey: "Software\Classes\SystemFileAssociations\.wv\shell\VTMediaConvert"; ValueType: string; ValueName: ""; ValueData: "{cm:ContextMenu}"; Flags: uninsdeletekey; Tasks: contextmenu; Check: not IsPortable
Root: HKA; Subkey: "Software\Classes\SystemFileAssociations\.wv\shell\VTMediaConvert"; ValueType: string; ValueName: "Icon"; ValueData: "{app}\{#MyAppExeName}"; Tasks: contextmenu; Check: not IsPortable
Root: HKA; Subkey: "Software\Classes\SystemFileAssociations\.wv\shell\VTMediaConvert"; ValueType: string; ValueName: "MultiSelectModel"; ValueData: "Player"; Tasks: contextmenu; Check: not IsPortable
Root: HKA; Subkey: "Software\Classes\SystemFileAssociations\.wv\shell\VTMediaConvert\command"; ValueType: string; ValueName: ""; ValueData: """{app}\{#MyAppExeName}"" ""%1"""; Tasks: contextmenu; Check: not IsPortable
Root: HKA; Subkey: "Software\Classes\SystemFileAssociations\.tta\shell\VTMediaConvert"; ValueType: string; ValueName: ""; ValueData: "{cm:ContextMenu}"; Flags: uninsdeletekey; Tasks: contextmenu; Check: not IsPortable
Root: HKA; Subkey: "Software\Classes\SystemFileAssociations\.tta\shell\VTMediaConvert"; ValueType: string; ValueName: "Icon"; ValueData: "{app}\{#MyAppExeName}"; Tasks: contextmenu; Check: not IsPortable
Root: HKA; Subkey: "Software\Classes\SystemFileAssociations\.tta\shell\VTMediaConvert"; ValueType: string; ValueName: "MultiSelectModel"; ValueData: "Player"; Tasks: contextmenu; Check: not IsPortable
Root: HKA; Subkey: "Software\Classes\SystemFileAssociations\.tta\shell\VTMediaConvert\command"; ValueType: string; ValueName: ""; ValueData: """{app}\{#MyAppExeName}"" ""%1"""; Tasks: contextmenu; Check: not IsPortable
Root: HKA; Subkey: "Software\Classes\SystemFileAssociations\.m4a\shell\VTMediaConvert"; ValueType: string; ValueName: ""; ValueData: "{cm:ContextMenu}"; Flags: uninsdeletekey; Tasks: contextmenu; Check: not IsPortable
Root: HKA; Subkey: "Software\Classes\SystemFileAssociations\.m4a\shell\VTMediaConvert"; ValueType: string; ValueName: "Icon"; ValueData: "{app}\{#MyAppExeName}"; Tasks: contextmenu; Check: not IsPortable
Root: HKA; Subkey: "Software\Classes\SystemFileAssociations\.m4a\shell\VTMediaConvert"; ValueType: string; ValueName: "MultiSelectModel"; ValueData: "Player"; Tasks: contextmenu; Check: not IsPortable
Root: HKA; Subkey: "Software\Classes\SystemFileAssociations\.m4a\shell\VTMediaConvert\command"; ValueType: string; ValueName: ""; ValueData: """{app}\{#MyAppExeName}"" ""%1"""; Tasks: contextmenu; Check: not IsPortable
Root: HKA; Subkey: "Software\Classes\SystemFileAssociations\.alac\shell\VTMediaConvert"; ValueType: string; ValueName: ""; ValueData: "{cm:ContextMenu}"; Flags: uninsdeletekey; Tasks: contextmenu; Check: not IsPortable
Root: HKA; Subkey: "Software\Classes\SystemFileAssociations\.alac\shell\VTMediaConvert"; ValueType: string; ValueName: "Icon"; ValueData: "{app}\{#MyAppExeName}"; Tasks: contextmenu; Check: not IsPortable
Root: HKA; Subkey: "Software\Classes\SystemFileAssociations\.alac\shell\VTMediaConvert"; ValueType: string; ValueName: "MultiSelectModel"; ValueData: "Player"; Tasks: contextmenu; Check: not IsPortable
Root: HKA; Subkey: "Software\Classes\SystemFileAssociations\.alac\shell\VTMediaConvert\command"; ValueType: string; ValueName: ""; ValueData: """{app}\{#MyAppExeName}"" ""%1"""; Tasks: contextmenu; Check: not IsPortable
Root: HKA; Subkey: "Software\Classes\SystemFileAssociations\.mp3\shell\VTMediaConvert"; ValueType: string; ValueName: ""; ValueData: "{cm:ContextMenu}"; Flags: uninsdeletekey; Tasks: contextmenu; Check: not IsPortable
Root: HKA; Subkey: "Software\Classes\SystemFileAssociations\.mp3\shell\VTMediaConvert"; ValueType: string; ValueName: "Icon"; ValueData: "{app}\{#MyAppExeName}"; Tasks: contextmenu; Check: not IsPortable
Root: HKA; Subkey: "Software\Classes\SystemFileAssociations\.mp3\shell\VTMediaConvert"; ValueType: string; ValueName: "MultiSelectModel"; ValueData: "Player"; Tasks: contextmenu; Check: not IsPortable
Root: HKA; Subkey: "Software\Classes\SystemFileAssociations\.mp3\shell\VTMediaConvert\command"; ValueType: string; ValueName: ""; ValueData: """{app}\{#MyAppExeName}"" ""%1"""; Tasks: contextmenu; Check: not IsPortable
Root: HKA; Subkey: "Software\Classes\SystemFileAssociations\.ogg\shell\VTMediaConvert"; ValueType: string; ValueName: ""; ValueData: "{cm:ContextMenu}"; Flags: uninsdeletekey; Tasks: contextmenu; Check: not IsPortable
Root: HKA; Subkey: "Software\Classes\SystemFileAssociations\.ogg\shell\VTMediaConvert"; ValueType: string; ValueName: "Icon"; ValueData: "{app}\{#MyAppExeName}"; Tasks: contextmenu; Check: not IsPortable
Root: HKA; Subkey: "Software\Classes\SystemFileAssociations\.ogg\shell\VTMediaConvert"; ValueType: string; ValueName: "MultiSelectModel"; ValueData: "Player"; Tasks: contextmenu; Check: not IsPortable
Root: HKA; Subkey: "Software\Classes\SystemFileAssociations\.ogg\shell\VTMediaConvert\command"; ValueType: string; ValueName: ""; ValueData: """{app}\{#MyAppExeName}"" ""%1"""; Tasks: contextmenu; Check: not IsPortable
Root: HKA; Subkey: "Software\Classes\SystemFileAssociations\.opus\shell\VTMediaConvert"; ValueType: string; ValueName: ""; ValueData: "{cm:ContextMenu}"; Flags: uninsdeletekey; Tasks: contextmenu; Check: not IsPortable
Root: HKA; Subkey: "Software\Classes\SystemFileAssociations\.opus\shell\VTMediaConvert"; ValueType: string; ValueName: "Icon"; ValueData: "{app}\{#MyAppExeName}"; Tasks: contextmenu; Check: not IsPortable
Root: HKA; Subkey: "Software\Classes\SystemFileAssociations\.opus\shell\VTMediaConvert"; ValueType: string; ValueName: "MultiSelectModel"; ValueData: "Player"; Tasks: contextmenu; Check: not IsPortable
Root: HKA; Subkey: "Software\Classes\SystemFileAssociations\.opus\shell\VTMediaConvert\command"; ValueType: string; ValueName: ""; ValueData: """{app}\{#MyAppExeName}"" ""%1"""; Tasks: contextmenu; Check: not IsPortable
Root: HKA; Subkey: "Software\Classes\SystemFileAssociations\.wma\shell\VTMediaConvert"; ValueType: string; ValueName: ""; ValueData: "{cm:ContextMenu}"; Flags: uninsdeletekey; Tasks: contextmenu; Check: not IsPortable
Root: HKA; Subkey: "Software\Classes\SystemFileAssociations\.wma\shell\VTMediaConvert"; ValueType: string; ValueName: "Icon"; ValueData: "{app}\{#MyAppExeName}"; Tasks: contextmenu; Check: not IsPortable
Root: HKA; Subkey: "Software\Classes\SystemFileAssociations\.wma\shell\VTMediaConvert"; ValueType: string; ValueName: "MultiSelectModel"; ValueData: "Player"; Tasks: contextmenu; Check: not IsPortable
Root: HKA; Subkey: "Software\Classes\SystemFileAssociations\.wma\shell\VTMediaConvert\command"; ValueType: string; ValueName: ""; ValueData: """{app}\{#MyAppExeName}"" ""%1"""; Tasks: contextmenu; Check: not IsPortable
Root: HKA; Subkey: "Software\Classes\SystemFileAssociations\.cue\shell\VTMediaConvert"; ValueType: string; ValueName: ""; ValueData: "{cm:ContextMenu}"; Flags: uninsdeletekey; Tasks: contextmenu; Check: not IsPortable
Root: HKA; Subkey: "Software\Classes\SystemFileAssociations\.cue\shell\VTMediaConvert"; ValueType: string; ValueName: "Icon"; ValueData: "{app}\{#MyAppExeName}"; Tasks: contextmenu; Check: not IsPortable
Root: HKA; Subkey: "Software\Classes\SystemFileAssociations\.cue\shell\VTMediaConvert"; ValueType: string; ValueName: "MultiSelectModel"; ValueData: "Player"; Tasks: contextmenu; Check: not IsPortable
Root: HKA; Subkey: "Software\Classes\SystemFileAssociations\.cue\shell\VTMediaConvert\command"; ValueType: string; ValueName: ""; ValueData: """{app}\{#MyAppExeName}"" ""%1"""; Tasks: contextmenu; Check: not IsPortable
Root: HKA; Subkey: "Software\Classes\SystemFileAssociations\.nrg\shell\VTMediaConvert"; ValueType: string; ValueName: ""; ValueData: "{cm:ContextMenu}"; Flags: uninsdeletekey; Tasks: contextmenu; Check: not IsPortable
Root: HKA; Subkey: "Software\Classes\SystemFileAssociations\.nrg\shell\VTMediaConvert"; ValueType: string; ValueName: "Icon"; ValueData: "{app}\{#MyAppExeName}"; Tasks: contextmenu; Check: not IsPortable
Root: HKA; Subkey: "Software\Classes\SystemFileAssociations\.nrg\shell\VTMediaConvert"; ValueType: string; ValueName: "MultiSelectModel"; ValueData: "Player"; Tasks: contextmenu; Check: not IsPortable
Root: HKA; Subkey: "Software\Classes\SystemFileAssociations\.nrg\shell\VTMediaConvert\command"; ValueType: string; ValueName: ""; ValueData: """{app}\{#MyAppExeName}"" ""%1"""; Tasks: contextmenu; Check: not IsPortable
Root: HKA; Subkey: "Software\Classes\SystemFileAssociations\.mp4\shell\VTMediaConvert"; ValueType: string; ValueName: ""; ValueData: "{cm:ContextMenu}"; Flags: uninsdeletekey; Tasks: contextmenu; Check: not IsPortable
Root: HKA; Subkey: "Software\Classes\SystemFileAssociations\.mp4\shell\VTMediaConvert"; ValueType: string; ValueName: "Icon"; ValueData: "{app}\{#MyAppExeName}"; Tasks: contextmenu; Check: not IsPortable
Root: HKA; Subkey: "Software\Classes\SystemFileAssociations\.mp4\shell\VTMediaConvert"; ValueType: string; ValueName: "MultiSelectModel"; ValueData: "Player"; Tasks: contextmenu; Check: not IsPortable
Root: HKA; Subkey: "Software\Classes\SystemFileAssociations\.mp4\shell\VTMediaConvert\command"; ValueType: string; ValueName: ""; ValueData: """{app}\{#MyAppExeName}"" ""%1"""; Tasks: contextmenu; Check: not IsPortable
Root: HKA; Subkey: "Software\Classes\SystemFileAssociations\.mkv\shell\VTMediaConvert"; ValueType: string; ValueName: ""; ValueData: "{cm:ContextMenu}"; Flags: uninsdeletekey; Tasks: contextmenu; Check: not IsPortable
Root: HKA; Subkey: "Software\Classes\SystemFileAssociations\.mkv\shell\VTMediaConvert"; ValueType: string; ValueName: "Icon"; ValueData: "{app}\{#MyAppExeName}"; Tasks: contextmenu; Check: not IsPortable
Root: HKA; Subkey: "Software\Classes\SystemFileAssociations\.mkv\shell\VTMediaConvert"; ValueType: string; ValueName: "MultiSelectModel"; ValueData: "Player"; Tasks: contextmenu; Check: not IsPortable
Root: HKA; Subkey: "Software\Classes\SystemFileAssociations\.mkv\shell\VTMediaConvert\command"; ValueType: string; ValueName: ""; ValueData: """{app}\{#MyAppExeName}"" ""%1"""; Tasks: contextmenu; Check: not IsPortable
Root: HKA; Subkey: "Software\Classes\SystemFileAssociations\.avi\shell\VTMediaConvert"; ValueType: string; ValueName: ""; ValueData: "{cm:ContextMenu}"; Flags: uninsdeletekey; Tasks: contextmenu; Check: not IsPortable
Root: HKA; Subkey: "Software\Classes\SystemFileAssociations\.avi\shell\VTMediaConvert"; ValueType: string; ValueName: "Icon"; ValueData: "{app}\{#MyAppExeName}"; Tasks: contextmenu; Check: not IsPortable
Root: HKA; Subkey: "Software\Classes\SystemFileAssociations\.avi\shell\VTMediaConvert"; ValueType: string; ValueName: "MultiSelectModel"; ValueData: "Player"; Tasks: contextmenu; Check: not IsPortable
Root: HKA; Subkey: "Software\Classes\SystemFileAssociations\.avi\shell\VTMediaConvert\command"; ValueType: string; ValueName: ""; ValueData: """{app}\{#MyAppExeName}"" ""%1"""; Tasks: contextmenu; Check: not IsPortable
Root: HKA; Subkey: "Software\Classes\SystemFileAssociations\.mov\shell\VTMediaConvert"; ValueType: string; ValueName: ""; ValueData: "{cm:ContextMenu}"; Flags: uninsdeletekey; Tasks: contextmenu; Check: not IsPortable
Root: HKA; Subkey: "Software\Classes\SystemFileAssociations\.mov\shell\VTMediaConvert"; ValueType: string; ValueName: "Icon"; ValueData: "{app}\{#MyAppExeName}"; Tasks: contextmenu; Check: not IsPortable
Root: HKA; Subkey: "Software\Classes\SystemFileAssociations\.mov\shell\VTMediaConvert"; ValueType: string; ValueName: "MultiSelectModel"; ValueData: "Player"; Tasks: contextmenu; Check: not IsPortable
Root: HKA; Subkey: "Software\Classes\SystemFileAssociations\.mov\shell\VTMediaConvert\command"; ValueType: string; ValueName: ""; ValueData: """{app}\{#MyAppExeName}"" ""%1"""; Tasks: contextmenu; Check: not IsPortable
Root: HKA; Subkey: "Software\Classes\SystemFileAssociations\.webm\shell\VTMediaConvert"; ValueType: string; ValueName: ""; ValueData: "{cm:ContextMenu}"; Flags: uninsdeletekey; Tasks: contextmenu; Check: not IsPortable
Root: HKA; Subkey: "Software\Classes\SystemFileAssociations\.webm\shell\VTMediaConvert"; ValueType: string; ValueName: "Icon"; ValueData: "{app}\{#MyAppExeName}"; Tasks: contextmenu; Check: not IsPortable
Root: HKA; Subkey: "Software\Classes\SystemFileAssociations\.webm\shell\VTMediaConvert"; ValueType: string; ValueName: "MultiSelectModel"; ValueData: "Player"; Tasks: contextmenu; Check: not IsPortable
Root: HKA; Subkey: "Software\Classes\SystemFileAssociations\.webm\shell\VTMediaConvert\command"; ValueType: string; ValueName: ""; ValueData: """{app}\{#MyAppExeName}"" ""%1"""; Tasks: contextmenu; Check: not IsPortable
Root: HKA; Subkey: "Software\Classes\SystemFileAssociations\.flv\shell\VTMediaConvert"; ValueType: string; ValueName: ""; ValueData: "{cm:ContextMenu}"; Flags: uninsdeletekey; Tasks: contextmenu; Check: not IsPortable
Root: HKA; Subkey: "Software\Classes\SystemFileAssociations\.flv\shell\VTMediaConvert"; ValueType: string; ValueName: "Icon"; ValueData: "{app}\{#MyAppExeName}"; Tasks: contextmenu; Check: not IsPortable
Root: HKA; Subkey: "Software\Classes\SystemFileAssociations\.flv\shell\VTMediaConvert"; ValueType: string; ValueName: "MultiSelectModel"; ValueData: "Player"; Tasks: contextmenu; Check: not IsPortable
Root: HKA; Subkey: "Software\Classes\SystemFileAssociations\.flv\shell\VTMediaConvert\command"; ValueType: string; ValueName: ""; ValueData: """{app}\{#MyAppExeName}"" ""%1"""; Tasks: contextmenu; Check: not IsPortable
Root: HKA; Subkey: "Software\Classes\SystemFileAssociations\.ts\shell\VTMediaConvert"; ValueType: string; ValueName: ""; ValueData: "{cm:ContextMenu}"; Flags: uninsdeletekey; Tasks: contextmenu; Check: not IsPortable
Root: HKA; Subkey: "Software\Classes\SystemFileAssociations\.ts\shell\VTMediaConvert"; ValueType: string; ValueName: "Icon"; ValueData: "{app}\{#MyAppExeName}"; Tasks: contextmenu; Check: not IsPortable
Root: HKA; Subkey: "Software\Classes\SystemFileAssociations\.ts\shell\VTMediaConvert"; ValueType: string; ValueName: "MultiSelectModel"; ValueData: "Player"; Tasks: contextmenu; Check: not IsPortable
Root: HKA; Subkey: "Software\Classes\SystemFileAssociations\.ts\shell\VTMediaConvert\command"; ValueType: string; ValueName: ""; ValueData: """{app}\{#MyAppExeName}"" ""%1"""; Tasks: contextmenu; Check: not IsPortable
Root: HKA; Subkey: "Software\Classes\SystemFileAssociations\.wmv\shell\VTMediaConvert"; ValueType: string; ValueName: ""; ValueData: "{cm:ContextMenu}"; Flags: uninsdeletekey; Tasks: contextmenu; Check: not IsPortable
Root: HKA; Subkey: "Software\Classes\SystemFileAssociations\.wmv\shell\VTMediaConvert"; ValueType: string; ValueName: "Icon"; ValueData: "{app}\{#MyAppExeName}"; Tasks: contextmenu; Check: not IsPortable
Root: HKA; Subkey: "Software\Classes\SystemFileAssociations\.wmv\shell\VTMediaConvert"; ValueType: string; ValueName: "MultiSelectModel"; ValueData: "Player"; Tasks: contextmenu; Check: not IsPortable
Root: HKA; Subkey: "Software\Classes\SystemFileAssociations\.wmv\shell\VTMediaConvert\command"; ValueType: string; ValueName: ""; ValueData: """{app}\{#MyAppExeName}"" ""%1"""; Tasks: contextmenu; Check: not IsPortable
Root: HKA; Subkey: "Software\Classes\SystemFileAssociations\.m4v\shell\VTMediaConvert"; ValueType: string; ValueName: ""; ValueData: "{cm:ContextMenu}"; Flags: uninsdeletekey; Tasks: contextmenu; Check: not IsPortable
Root: HKA; Subkey: "Software\Classes\SystemFileAssociations\.m4v\shell\VTMediaConvert"; ValueType: string; ValueName: "Icon"; ValueData: "{app}\{#MyAppExeName}"; Tasks: contextmenu; Check: not IsPortable
Root: HKA; Subkey: "Software\Classes\SystemFileAssociations\.m4v\shell\VTMediaConvert"; ValueType: string; ValueName: "MultiSelectModel"; ValueData: "Player"; Tasks: contextmenu; Check: not IsPortable
Root: HKA; Subkey: "Software\Classes\SystemFileAssociations\.m4v\shell\VTMediaConvert\command"; ValueType: string; ValueName: ""; ValueData: """{app}\{#MyAppExeName}"" ""%1"""; Tasks: contextmenu; Check: not IsPortable
Root: HKA; Subkey: "Software\Classes\SystemFileAssociations\.m2ts\shell\VTMediaConvert"; ValueType: string; ValueName: ""; ValueData: "{cm:ContextMenu}"; Flags: uninsdeletekey; Tasks: contextmenu; Check: not IsPortable
Root: HKA; Subkey: "Software\Classes\SystemFileAssociations\.m2ts\shell\VTMediaConvert"; ValueType: string; ValueName: "Icon"; ValueData: "{app}\{#MyAppExeName}"; Tasks: contextmenu; Check: not IsPortable
Root: HKA; Subkey: "Software\Classes\SystemFileAssociations\.m2ts\shell\VTMediaConvert"; ValueType: string; ValueName: "MultiSelectModel"; ValueData: "Player"; Tasks: contextmenu; Check: not IsPortable
Root: HKA; Subkey: "Software\Classes\SystemFileAssociations\.m2ts\shell\VTMediaConvert\command"; ValueType: string; ValueName: ""; ValueData: """{app}\{#MyAppExeName}"" ""%1"""; Tasks: contextmenu; Check: not IsPortable
Root: HKA; Subkey: "Software\Classes\SystemFileAssociations\.vob\shell\VTMediaConvert"; ValueType: string; ValueName: ""; ValueData: "{cm:ContextMenu}"; Flags: uninsdeletekey; Tasks: contextmenu; Check: not IsPortable
Root: HKA; Subkey: "Software\Classes\SystemFileAssociations\.vob\shell\VTMediaConvert"; ValueType: string; ValueName: "Icon"; ValueData: "{app}\{#MyAppExeName}"; Tasks: contextmenu; Check: not IsPortable
Root: HKA; Subkey: "Software\Classes\SystemFileAssociations\.vob\shell\VTMediaConvert"; ValueType: string; ValueName: "MultiSelectModel"; ValueData: "Player"; Tasks: contextmenu; Check: not IsPortable
Root: HKA; Subkey: "Software\Classes\SystemFileAssociations\.vob\shell\VTMediaConvert\command"; ValueType: string; ValueName: ""; ValueData: """{app}\{#MyAppExeName}"" ""%1"""; Tasks: contextmenu; Check: not IsPortable
Root: HKA; Subkey: "Software\Classes\SystemFileAssociations\.jpg\shell\VTMediaConvert"; ValueType: string; ValueName: ""; ValueData: "{cm:ContextMenu}"; Flags: uninsdeletekey; Tasks: contextmenu; Check: not IsPortable
Root: HKA; Subkey: "Software\Classes\SystemFileAssociations\.jpg\shell\VTMediaConvert"; ValueType: string; ValueName: "Icon"; ValueData: "{app}\{#MyAppExeName}"; Tasks: contextmenu; Check: not IsPortable
Root: HKA; Subkey: "Software\Classes\SystemFileAssociations\.jpg\shell\VTMediaConvert"; ValueType: string; ValueName: "MultiSelectModel"; ValueData: "Player"; Tasks: contextmenu; Check: not IsPortable
Root: HKA; Subkey: "Software\Classes\SystemFileAssociations\.jpg\shell\VTMediaConvert\command"; ValueType: string; ValueName: ""; ValueData: """{app}\{#MyAppExeName}"" ""%1"""; Tasks: contextmenu; Check: not IsPortable
Root: HKA; Subkey: "Software\Classes\SystemFileAssociations\.jpeg\shell\VTMediaConvert"; ValueType: string; ValueName: ""; ValueData: "{cm:ContextMenu}"; Flags: uninsdeletekey; Tasks: contextmenu; Check: not IsPortable
Root: HKA; Subkey: "Software\Classes\SystemFileAssociations\.jpeg\shell\VTMediaConvert"; ValueType: string; ValueName: "Icon"; ValueData: "{app}\{#MyAppExeName}"; Tasks: contextmenu; Check: not IsPortable
Root: HKA; Subkey: "Software\Classes\SystemFileAssociations\.jpeg\shell\VTMediaConvert"; ValueType: string; ValueName: "MultiSelectModel"; ValueData: "Player"; Tasks: contextmenu; Check: not IsPortable
Root: HKA; Subkey: "Software\Classes\SystemFileAssociations\.jpeg\shell\VTMediaConvert\command"; ValueType: string; ValueName: ""; ValueData: """{app}\{#MyAppExeName}"" ""%1"""; Tasks: contextmenu; Check: not IsPortable
Root: HKA; Subkey: "Software\Classes\SystemFileAssociations\.png\shell\VTMediaConvert"; ValueType: string; ValueName: ""; ValueData: "{cm:ContextMenu}"; Flags: uninsdeletekey; Tasks: contextmenu; Check: not IsPortable
Root: HKA; Subkey: "Software\Classes\SystemFileAssociations\.png\shell\VTMediaConvert"; ValueType: string; ValueName: "Icon"; ValueData: "{app}\{#MyAppExeName}"; Tasks: contextmenu; Check: not IsPortable
Root: HKA; Subkey: "Software\Classes\SystemFileAssociations\.png\shell\VTMediaConvert"; ValueType: string; ValueName: "MultiSelectModel"; ValueData: "Player"; Tasks: contextmenu; Check: not IsPortable
Root: HKA; Subkey: "Software\Classes\SystemFileAssociations\.png\shell\VTMediaConvert\command"; ValueType: string; ValueName: ""; ValueData: """{app}\{#MyAppExeName}"" ""%1"""; Tasks: contextmenu; Check: not IsPortable
Root: HKA; Subkey: "Software\Classes\SystemFileAssociations\.webp\shell\VTMediaConvert"; ValueType: string; ValueName: ""; ValueData: "{cm:ContextMenu}"; Flags: uninsdeletekey; Tasks: contextmenu; Check: not IsPortable
Root: HKA; Subkey: "Software\Classes\SystemFileAssociations\.webp\shell\VTMediaConvert"; ValueType: string; ValueName: "Icon"; ValueData: "{app}\{#MyAppExeName}"; Tasks: contextmenu; Check: not IsPortable
Root: HKA; Subkey: "Software\Classes\SystemFileAssociations\.webp\shell\VTMediaConvert"; ValueType: string; ValueName: "MultiSelectModel"; ValueData: "Player"; Tasks: contextmenu; Check: not IsPortable
Root: HKA; Subkey: "Software\Classes\SystemFileAssociations\.webp\shell\VTMediaConvert\command"; ValueType: string; ValueName: ""; ValueData: """{app}\{#MyAppExeName}"" ""%1"""; Tasks: contextmenu; Check: not IsPortable
Root: HKA; Subkey: "Software\Classes\SystemFileAssociations\.bmp\shell\VTMediaConvert"; ValueType: string; ValueName: ""; ValueData: "{cm:ContextMenu}"; Flags: uninsdeletekey; Tasks: contextmenu; Check: not IsPortable
Root: HKA; Subkey: "Software\Classes\SystemFileAssociations\.bmp\shell\VTMediaConvert"; ValueType: string; ValueName: "Icon"; ValueData: "{app}\{#MyAppExeName}"; Tasks: contextmenu; Check: not IsPortable
Root: HKA; Subkey: "Software\Classes\SystemFileAssociations\.bmp\shell\VTMediaConvert"; ValueType: string; ValueName: "MultiSelectModel"; ValueData: "Player"; Tasks: contextmenu; Check: not IsPortable
Root: HKA; Subkey: "Software\Classes\SystemFileAssociations\.bmp\shell\VTMediaConvert\command"; ValueType: string; ValueName: ""; ValueData: """{app}\{#MyAppExeName}"" ""%1"""; Tasks: contextmenu; Check: not IsPortable
Root: HKA; Subkey: "Software\Classes\SystemFileAssociations\.tif\shell\VTMediaConvert"; ValueType: string; ValueName: ""; ValueData: "{cm:ContextMenu}"; Flags: uninsdeletekey; Tasks: contextmenu; Check: not IsPortable
Root: HKA; Subkey: "Software\Classes\SystemFileAssociations\.tif\shell\VTMediaConvert"; ValueType: string; ValueName: "Icon"; ValueData: "{app}\{#MyAppExeName}"; Tasks: contextmenu; Check: not IsPortable
Root: HKA; Subkey: "Software\Classes\SystemFileAssociations\.tif\shell\VTMediaConvert"; ValueType: string; ValueName: "MultiSelectModel"; ValueData: "Player"; Tasks: contextmenu; Check: not IsPortable
Root: HKA; Subkey: "Software\Classes\SystemFileAssociations\.tif\shell\VTMediaConvert\command"; ValueType: string; ValueName: ""; ValueData: """{app}\{#MyAppExeName}"" ""%1"""; Tasks: contextmenu; Check: not IsPortable
Root: HKA; Subkey: "Software\Classes\SystemFileAssociations\.tiff\shell\VTMediaConvert"; ValueType: string; ValueName: ""; ValueData: "{cm:ContextMenu}"; Flags: uninsdeletekey; Tasks: contextmenu; Check: not IsPortable
Root: HKA; Subkey: "Software\Classes\SystemFileAssociations\.tiff\shell\VTMediaConvert"; ValueType: string; ValueName: "Icon"; ValueData: "{app}\{#MyAppExeName}"; Tasks: contextmenu; Check: not IsPortable
Root: HKA; Subkey: "Software\Classes\SystemFileAssociations\.tiff\shell\VTMediaConvert"; ValueType: string; ValueName: "MultiSelectModel"; ValueData: "Player"; Tasks: contextmenu; Check: not IsPortable
Root: HKA; Subkey: "Software\Classes\SystemFileAssociations\.tiff\shell\VTMediaConvert\command"; ValueType: string; ValueName: ""; ValueData: """{app}\{#MyAppExeName}"" ""%1"""; Tasks: contextmenu; Check: not IsPortable
Root: HKA; Subkey: "Software\Classes\SystemFileAssociations\.gif\shell\VTMediaConvert"; ValueType: string; ValueName: ""; ValueData: "{cm:ContextMenu}"; Flags: uninsdeletekey; Tasks: contextmenu; Check: not IsPortable
Root: HKA; Subkey: "Software\Classes\SystemFileAssociations\.gif\shell\VTMediaConvert"; ValueType: string; ValueName: "Icon"; ValueData: "{app}\{#MyAppExeName}"; Tasks: contextmenu; Check: not IsPortable
Root: HKA; Subkey: "Software\Classes\SystemFileAssociations\.gif\shell\VTMediaConvert"; ValueType: string; ValueName: "MultiSelectModel"; ValueData: "Player"; Tasks: contextmenu; Check: not IsPortable
Root: HKA; Subkey: "Software\Classes\SystemFileAssociations\.gif\shell\VTMediaConvert\command"; ValueType: string; ValueName: ""; ValueData: """{app}\{#MyAppExeName}"" ""%1"""; Tasks: contextmenu; Check: not IsPortable
Root: HKA; Subkey: "Software\Classes\Directory\shell\VTMediaConvert"; ValueType: string; ValueName: ""; ValueData: "{cm:ContextMenu}"; Flags: uninsdeletekey; Tasks: contextmenu; Check: not IsPortable
Root: HKA; Subkey: "Software\Classes\Directory\shell\VTMediaConvert"; ValueType: string; ValueName: "Icon"; ValueData: "{app}\{#MyAppExeName}"; Tasks: contextmenu; Check: not IsPortable
Root: HKA; Subkey: "Software\Classes\Directory\shell\VTMediaConvert"; ValueType: string; ValueName: "MultiSelectModel"; ValueData: "Player"; Tasks: contextmenu; Check: not IsPortable
Root: HKA; Subkey: "Software\Classes\Directory\shell\VTMediaConvert\command"; ValueType: string; ValueName: ""; ValueData: """{app}\{#MyAppExeName}"" ""%1"""; Tasks: contextmenu; Check: not IsPortable

[Run]
Filename: "{app}\{#MyGuideFile}"; Description: "{cm:RunGuide}"; Flags: postinstall shellexec skipifsilent
Filename: "{app}\{#MyAppExeName}"; Description: "{cm:RunApp}"; Flags: nowait postinstall skipifsilent

[Code]
var
  ModePage: TWizardPage;
  StandardRadio, PortableRadio: TNewRadioButton;
  NoteLabel: TNewStaticText;

function IsPortable: Boolean;
begin
  if ModePage = nil then
    Result := CompareText(ExpandConstant('{param:PORTABLE|0}'), '1') = 0
  else
    Result := PortableRadio.Checked;
end;

procedure InitializeWizard;
begin
  ModePage := CreateCustomPage(wpWelcome, CustomMessage('ModeTitle'), CustomMessage('ModeSubtitle'));

  StandardRadio := TNewRadioButton.Create(ModePage);
  StandardRadio.Parent := ModePage.Surface;
  StandardRadio.Left := 0;
  StandardRadio.Top := 8;
  StandardRadio.Width := ModePage.SurfaceWidth;
  StandardRadio.Height := ScaleY(34);
  StandardRadio.Caption := CustomMessage('ModeStandard');

  PortableRadio := TNewRadioButton.Create(ModePage);
  PortableRadio.Parent := ModePage.Surface;
  PortableRadio.Left := 0;
  PortableRadio.Top := StandardRadio.Top + StandardRadio.Height + ScaleY(12);
  PortableRadio.Width := ModePage.SurfaceWidth;
  PortableRadio.Height := ScaleY(48);
  PortableRadio.Caption := CustomMessage('ModePortable');

  NoteLabel := TNewStaticText.Create(ModePage);
  NoteLabel.Parent := ModePage.Surface;
  NoteLabel.Left := 0;
  NoteLabel.Top := PortableRadio.Top + PortableRadio.Height + ScaleY(18);
  NoteLabel.Width := ModePage.SurfaceWidth;
  NoteLabel.AutoSize := False;
  NoteLabel.WordWrap := True;
  NoteLabel.Height := ScaleY(40);
  NoteLabel.Caption := CustomMessage('ModeNote');

  if CompareText(ExpandConstant('{param:PORTABLE|0}'), '1') = 0 then
    PortableRadio.Checked := True
  else
    StandardRadio.Checked := True;
end;

procedure CurPageChanged(CurPageID: Integer);
begin
  { Gợi ý thư mục mặc định dễ ghi cho Portable khi bước vào trang chọn thư mục. }
  if (CurPageID = wpSelectDir) and IsPortable and (Pos(ExpandConstant('{autopf}'), WizardForm.DirEdit.Text) = 1) then
    WizardForm.DirEdit.Text := ExpandConstant('{userdocs}\') + CustomMessage('PortableDir');
end;

function ShouldSkipPage(PageID: Integer): Boolean;
begin
  Result := False;
  if IsPortable and ((PageID = wpSelectTasks) or (PageID = wpSelectProgramGroup)) then
    Result := True;
end;
