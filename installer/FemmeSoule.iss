; Femme Soule AI - универсальный установщик для Windows 8 - 11 (x64)
;
; Собирается скриптом scripts\build-release.ps1 через Inno Setup 7 (ISCC.exe).
; В одном установщике лежат две сборки приложения:
;   net8   - самодостаточная .NET 8 для Windows 10 2004+ (build 19041) и Windows 11;
;   net462 - .NET Framework 4.6.2 для Windows 8 / 8.1 и старых сборок Windows 10.
; Нужный вариант выбирается при установке по версии Windows.
; Модель Whisper уже внутри (assets\speech), а языковые модели в установщик не входят:
; их скачивают в окне настроек приложения.

#define AppName "Femme Soule AI"
#define AppExeName "FemmeSouleAI.exe"
#define AppPublisher "Femme Soule"
#define AppId "{{FBAE7877-126C-444C-8EFC-DAA0C32486BA}"

#ifndef AppVersion
  #define AppVersion "1.0.1"
#endif
#ifndef StageDir
  #define StageDir "..\dist\stage"
#endif
#ifndef OutputDir
  #define OutputDir "..\dist"
#endif
#ifndef RepoUrl
  #define RepoUrl ""
#endif
#ifndef OllamaUrl
  #define OllamaUrl "https://ollama.com/download/OllamaSetup.exe"
#endif

[Setup]
AppId={#AppId}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher={#AppPublisher}
#if Len(RepoUrl) > 0
AppPublisherURL={#RepoUrl}
AppSupportURL={#RepoUrl}
AppUpdatesURL={#RepoUrl}/releases
#endif
VersionInfoVersion={#AppVersion}
VersionInfoCompany={#AppPublisher}
VersionInfoDescription={#AppName} - установщик
VersionInfoProductName={#AppName}
VersionInfoProductVersion={#AppVersion}
DefaultDirName={autopf}\FemmeSouleAI
DefaultGroupName={#AppName}
DisableDirPage=yes
DisableProgramGroupPage=yes
AllowNoIcons=yes
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=6.2
WizardStyle=modern dynamic
SetupIconFile=..\src\Companion.App\assets\icon.ico
WizardSmallImageFile=wizard-small.png
WizardImageFile=wizard-image.png
UninstallDisplayIcon={app}\{#AppExeName}
UninstallDisplayName={#AppName}
OutputDir={#OutputDir}
OutputBaseFilename=FemmeSoule-Setup
Compression=lzma2/normal
SolidCompression=yes
SetupLogging=yes

[Languages]
Name: "russian"; MessagesFile: "compiler:Languages\Russian.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked
Name: "installollama"; Description: "{cm:TaskOllama}"; GroupDescription: "{cm:TaskGroup}"; Check: ShouldOfferOllama

[Files]
; Общие ассеты (кадры персонажа, озвучка, модель Whisper) кладутся один раз.
Source: "{#StageDir}\assets\*"; DestDir: "{app}\assets"; Flags: ignoreversion recursesubdirs createallsubdirs
; Выбранная по версии Windows сборка приложения.
Source: "{#StageDir}\net8\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs; Check: IsNet8Capable
Source: "{#StageDir}\net462\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs; Check: IsNet462Capable

[Icons]
Name: "{autoprograms}\{#AppName}\{#AppName}"; Filename: "{app}\{#AppExeName}"; Comment: "{#AppName}"
Name: "{autoprograms}\{#AppName}\Удалить {#AppName}"; Filename: "{uninstallexe}"; IconFilename: "{app}\{#AppExeName}"; Comment: "{cm:UninstallProgram,{#AppName}}"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExeName}"; Tasks: desktopicon; Comment: "{#AppName}"

[Run]
Filename: "{app}\{#AppExeName}"; Description: "{cm:LaunchProgram,{#AppName}}"; Flags: nowait postinstall skipifsilent

[CustomMessages]
russian.TaskGroup=Дополнительные компоненты
russian.TaskOllama=Установить Ollama (около 2 ГБ) для локальных ответов
russian.OllamaDownloadTitle=Загрузка Ollama
russian.OllamaDownloadDesc=Скачиваю Ollama с официального сайта (около 2 ГБ). Это может занять несколько минут.
russian.OllamaDownloadFailed=Не удалось скачать Ollama: %1%n%nУстановка продолжится без Ollama. Позже её можно поставить вручную с сайта ollama.com, а модель скачать в окне настроек приложения.
russian.OllamaInstalling=Установка Ollama...
russian.OllamaDoneNote=Ollama установлена. Языковые модели в установщик не входят - скачайте нужную модель в окне настроек приложения (правый клик по Фам > «Настройки»).
russian.OllamaFailedNote=Ollama не удалось установить автоматически. Поставьте её вручную с сайта ollama.com, а языковую модель скачайте в окне настроек приложения.
russian.OllamaSkippedNote=Ollama не установлена: локальные ответы заработают после её установки с сайта ollama.com и скачивания модели в окне настроек приложения.
russian.OllamaUnsupportedNote=На этой версии Windows Ollama не работает (нужна Windows 10 2004 или новее), поэтому локальные ответы здесь недоступны.
russian.Net462Missing=Для Femme Soule AI на этой версии Windows нужен .NET Framework 4.6.2 или новее.%n%nСейчас откроется официальная страница загрузки Microsoft. Установите .NET Framework 4.6.2 и снова запустите установщик Femme Soule AI.

[Code]
const
  OllamaBaseName = 'OllamaSetup.exe';
  Net462Url = 'https://dotnet.microsoft.com/ru-ru/download/dotnet-framework/net462';
  Net462MinRelease = 394802;

var
  DownloadPage: TDownloadWizardPage;
  OllamaPlanned: Boolean;
  OllamaDownloaded: Boolean;
  OllamaInstallDone: Boolean;
  OllamaInstallFailed: Boolean;

function IsNet8Capable(): Boolean;
var
  V: TWindowsVersion;
begin
  GetWindowsVersionEx(V);
  Result := (V.Major > 10) or ((V.Major = 10) and (V.Build >= 19041));
end;

function IsNet462Capable(): Boolean;
begin
  Result := not IsNet8Capable();
end;

function ReadNet462Release(): Cardinal;
var
  Release: Cardinal;
begin
  Result := 0;
  if RegQueryDWordValue(HKLM64, 'SOFTWARE\Microsoft\NET Framework Setup\NDP\v4\Full', 'Release', Release) then
    Result := Release
  else if RegQueryDWordValue(HKLM32, 'SOFTWARE\Microsoft\NET Framework Setup\NDP\v4\Full', 'Release', Release) then
    Result := Release;
end;

function IsOllamaInstalled(): Boolean;
var
  PathEnv, Item: String;
  P: Integer;
begin
  Result := False;
  if FileExists(ExpandConstant('{userpf}\Ollama\ollama.exe')) then
  begin
    Result := True;
    Exit;
  end;
  if FileExists(ExpandConstant('{commonpf64}\Ollama\ollama.exe')) then
  begin
    Result := True;
    Exit;
  end;
  if FileExists(ExpandConstant('{commonpf32}\Ollama\ollama.exe')) then
  begin
    Result := True;
    Exit;
  end;

  PathEnv := GetEnv('PATH');
  while Length(PathEnv) > 0 do
  begin
    P := Pos(';', PathEnv);
    if P > 0 then
    begin
      Item := Copy(PathEnv, 1, P - 1);
      Delete(PathEnv, 1, P);
    end
    else
    begin
      Item := PathEnv;
      PathEnv := '';
    end;
    Item := Trim(Item);
    if (Length(Item) >= 2) and (Item[1] = '"') and (Item[Length(Item)] = '"') then
      Item := Copy(Item, 2, Length(Item) - 2);
    if (Length(Item) > 0) and FileExists(AddBackslash(Item) + 'ollama.exe') then
    begin
      Result := True;
      Exit;
    end;
  end;
end;

function ShouldOfferOllama(): Boolean;
begin
  Result := IsNet8Capable() and (not IsOllamaInstalled());
end;

function OllamaExplicitlySelected(): Boolean;
var
  I: Integer;
  Param: String;
begin
  // В тихом режиме задачу Ollama включаем, только если её явно указали в командной строке
  // (например, /MERGETASKS="installollama"): иначе тихая установка не должна тянуть 2 ГБ из сети.
  Result := False;
  for I := 1 to ParamCount do
  begin
    Param := UpperCase(ParamStr(I));
    if ((Copy(Param, 1, 12) = '/MERGETASKS=') or (Copy(Param, 1, 7) = '/TASKS=')) and
       (Pos('INSTALLOLLAMA', Param) > 0) and (Pos('!INSTALLOLLAMA', Param) = 0) then
    begin
      Result := True;
      Exit;
    end;
  end;
end;

function ShouldInstallOllamaTask(): Boolean;
begin
  Result := ShouldOfferOllama() and WizardIsTaskSelected('installollama');
  if Result and WizardSilent then
    Result := OllamaExplicitlySelected();
end;

function InitializeSetup(): Boolean;
var
  ErrorCode: Integer;
  Release: Cardinal;
begin
  Result := True;
  if not IsNet8Capable() then
  begin
    Release := ReadNet462Release();
    if Release < Net462MinRelease then
    begin
      Log(Format('.NET Framework 4.6.2 not found (Release=%d); offering the Microsoft download page.', [Release]));
      if not WizardSilent then
      begin
        if MsgBox(CustomMessage('Net462Missing'), mbError, MB_YESNO) = IDYES then
          ShellExec('open', Net462Url, '', '', SW_SHOWNORMAL, ewNoWait, ErrorCode);
      end;
      Result := False;
    end;
  end;
end;

function UpdateReadyMemo(Space, NewLine, MemoUserInfoInfo, MemoDirInfo, MemoTypeInfo, MemoComponentsInfo, MemoGroupInfo, MemoTasksInfo: String): String;
var
  S: String;
begin
  S := 'Папка установки:' + NewLine + Space + ExpandConstant('{app}');
  if IsNet8Capable() then
    S := S + NewLine + NewLine +
      'Сборка для Windows 10 (2004 или новее) и Windows 11:' + NewLine +
      Space + 'самодостаточная .NET 8.'
  else
    S := S + NewLine + NewLine +
      'Сборка для Windows 8 / 8.1 и старых версий Windows 10:' + NewLine +
      Space + '.NET Framework 4.6.2.';
  if MemoTasksInfo <> '' then
    S := S + NewLine + NewLine + MemoTasksInfo;
  S := S + NewLine + NewLine +
    'Модель распознавания речи Whisper уже внутри установщика.' + NewLine +
    'Языковые модели в установщик не входят: их можно скачать позже' + NewLine +
    'в окне настроек приложения.';
  Result := S;
end;

procedure InitializeWizard();
begin
  DownloadPage := CreateDownloadPage(CustomMessage('OllamaDownloadTitle'), CustomMessage('OllamaDownloadDesc'), nil);
  DownloadPage.ShowBaseNameInsteadOfUrl := True;
end;

function NextButtonClick(CurPageID: Integer): Boolean;
var
  Error: String;
begin
  Result := True;
  if CurPageID = wpReady then
  begin
    OllamaPlanned := ShouldInstallOllamaTask();
    if OllamaPlanned then
    begin
      if OllamaDownloaded and FileExists(ExpandConstant('{tmp}\' + OllamaBaseName)) then
        Log('Ollama installer is already downloaded.')
      else
      begin
        OllamaDownloaded := False;
        DownloadPage.Clear;
        DownloadPage.Add('{#OllamaUrl}', OllamaBaseName, '');
        DownloadPage.Show;
        try
          try
            DownloadPage.Download;
            OllamaDownloaded := True;
            Log('Ollama downloaded: ' + OllamaBaseName);
          except
            if DownloadPage.AbortedByUser then
            begin
              Log('Ollama download aborted by user.');
              OllamaPlanned := False;
              Result := False;
            end
            else
            begin
              Error := Format('%s: %s', [DownloadPage.LastBaseNameOrUrl, GetExceptionMessage]);
              Log('Ollama download failed: ' + Error);
              OllamaPlanned := False;
              if not WizardSilent then
                MsgBox(FmtMessage(CustomMessage('OllamaDownloadFailed'), [Error]), mbError, MB_OK);
              Result := True;
            end;
          end;
        finally
          DownloadPage.Hide;
        end;
      end;
    end;
  end;
end;

procedure CurStepChanged(CurStep: TSetupStep);
var
  SetupExe: String;
  ResultCode: Integer;
begin
  if CurStep = ssPostInstall then
  begin
    if OllamaPlanned and OllamaDownloaded and (not IsOllamaInstalled()) then
    begin
      SetupExe := ExpandConstant('{tmp}\' + OllamaBaseName);
      if FileExists(SetupExe) then
      begin
        WizardForm.StatusLabel.Caption := CustomMessage('OllamaInstalling');
        WizardForm.Refresh;
        Log('Running Ollama installer: ' + SetupExe);
        ResultCode := -1;
        if Exec(SetupExe, '/VERYSILENT /SUPPRESSMSGBOXES /NORESTART', '', SW_HIDE, ewWaitUntilTerminated, ResultCode) and (ResultCode = 0) then
        begin
          OllamaInstallDone := True;
          Log('Ollama installer finished with exit code 0.');
        end
        else
        begin
          OllamaInstallFailed := True;
          Log(Format('Ollama installer failed (exit code %d).', [ResultCode]));
        end;
      end
      else
      begin
        OllamaInstallFailed := True;
        Log('Ollama installer file is missing in {tmp}.');
      end;
    end;
  end;
end;

procedure AppendFinishedNote(const Note: String);
var
  Gap, Offset: Integer;
begin
  if Note = '' then
    Exit;
  with WizardForm do
  begin
    Gap := NoRadio.Top - YesRadio.Top;
    FinishedLabel.Caption := FinishedLabel.Caption + #13#10#13#10 + Note;
    AdjustLabelHeight(FinishedLabel);
    Offset := FinishedLabel.Top + FinishedLabel.Height + 10 - RunList.Top;
    if Offset > 0 then
    begin
      IncTopDecHeight(RunList, Offset);
      YesRadio.Top := YesRadio.Top + Offset;
      NoRadio.Top := YesRadio.Top + Gap;
    end;
  end;
end;

procedure CurPageChanged(CurPageID: Integer);
var
  Note: String;
begin
  if CurPageID = wpFinished then
  begin
    if OllamaInstallDone then
      Note := CustomMessage('OllamaDoneNote')
    else if OllamaInstallFailed then
      Note := CustomMessage('OllamaFailedNote')
    else if not IsOllamaInstalled() then
    begin
      if ShouldOfferOllama() then
        Note := CustomMessage('OllamaSkippedNote')
      else
        Note := CustomMessage('OllamaUnsupportedNote');
    end
    else
      Note := '';
    AppendFinishedNote(Note);
  end;
end;
