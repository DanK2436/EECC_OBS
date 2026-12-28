; Installateur Windows du serveur EECC. Compilé par build.ps1.
; /DTEST : essai sans droits d'administrateur, qui ne touche pas à Windows.
#ifndef Source
  #define Source "..\dist\eecc-server"
#endif
#ifndef Out
  #define Out "..\dist"
#endif

[Setup]
AppId={{8D1F4C52-3B7A-4E0E-9C55-1E2B6A7F9D30}
AppName=EECC Serveur
AppVersion=1.0.0
AppPublisher=EECC
DefaultDirName={autopf}\EECC Serveur
DisableProgramGroupPage=yes
#ifdef TEST
PrivilegesRequired=lowest
OutputBaseFilename=EECC-Serveur-essai
#else
PrivilegesRequired=admin
OutputBaseFilename=EECC-Serveur-Installateur
#endif
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0
OutputDir={#Out}
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
UninstallDisplayName=EECC Serveur

[Languages]
Name: "french"; MessagesFile: "compiler:Languages\French.isl"

[Tasks]
Name: "veille"; Description: "Empêcher ce PC de se mettre en veille (recommandé pour un serveur)"

[InstallDelete]
; Une mise à jour ne garde aucun ancien fichier de programme. Les données sont ailleurs.
Type: filesandordirs; Name: "{app}\api"
Type: filesandordirs; Name: "{app}\console"
Type: filesandordirs; Name: "{app}\runtime"

[Files]
Source: "{#Source}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Run]
Filename: "{app}\Console EECC.url"; Description: "Ouvrir la console pour créer l'administrateur"; Flags: postinstall shellexec skipifsilent; Check: ConsoleReady

[UninstallRun]
#ifdef TEST
Filename: "{sys}\WindowsPowerShell\v1.0\powershell.exe"; Parameters: "-NoProfile -ExecutionPolicy Bypass -File ""{app}\setup.ps1"" -Desinstaller -SansSysteme"; Flags: runhidden; RunOnceId: "retrait"
#else
Filename: "{sys}\WindowsPowerShell\v1.0\powershell.exe"; Parameters: "-NoProfile -ExecutionPolicy Bypass -File ""{app}\setup.ps1"" -Desinstaller"; Flags: runhidden; RunOnceId: "retrait"
#endif

[UninstallDelete]
; Les fichiers précompilés créés après la copie.
Type: filesandordirs; Name: "{app}\api"
Type: filesandordirs; Name: "{app}\runtime"

[Code]
var
  StoragePage: TInputDirWizardPage;
  AddressPage: TInputQueryWizardPage;

function DataDir(): String;
begin
  Result := ExpandConstant('{param:DONNEES|}');
  if Result = '' then
    Result := ExpandConstant('{commonappdata}\EECC\Serveur');
end;

function FirstInstall(): Boolean;
begin
  Result := not FileExists(DataDir() + '\config.json');
end;

{ Absent si la mise en route a échoué : rien à ouvrir. }
function ConsoleReady(): Boolean;
begin
  Result := FileExists(ExpandConstant('{app}\Console EECC.url'));
end;

{ Le disque qui a le plus de place, en dehors de celui de Windows s'il y en a un autre. }
function ProposedStorage(): String;
var
  I: Integer;
  Free, Total, Best: Int64;
  Root, System: String;
begin
  System := Uppercase(ExpandConstant('{sd}'));
  Result := System + '\EECC';
  Best := 0;
  for I := Ord('C') to Ord('Z') do
  begin
    Root := Chr(I) + ':';
    if (Root <> System) and GetSpaceOnDisk64(Root + '\', Free, Total) and (Free > Best) then
    begin
      Best := Free;
      Result := Root + '\EECC';
    end;
  end;
end;

{ L'adresse de ce PC sur le réseau, pour la proposer. }
function LanAddress(): String;
var
  Code: Integer;
  Target: String;
  Lines: TArrayOfString;
begin
  Result := '';
  Target := ExpandConstant('{tmp}\ip.txt');
  if Exec(ExpandConstant('{sys}\WindowsPowerShell\v1.0\powershell.exe'),
    '-NoProfile -Command "(Get-NetIPConfiguration | Where-Object IPv4DefaultGateway | Select-Object -First 1).IPv4Address.IPAddress | Set-Content -Encoding ascii ''' + Target + '''"',
    '', SW_HIDE, ewWaitUntilTerminated, Code) and LoadStringsFromFile(Target, Lines) and (GetArrayLength(Lines) > 0) then
    Result := Trim(Lines[0]);
end;

procedure InitializeWizard();
begin
  StoragePage := CreateInputDirPage(wpSelectDir, 'Disque de stockage',
    'Où ranger les directs, les fichiers et les copies de sauvegarde ?',
    'Choisissez un dossier sur le disque branché à ce PC. D''autres disques pourront être ajoutés ensuite dans la console.',
    False, 'EECC');
  StoragePage.Add('');
  StoragePage.Values[0] := ExpandConstant('{param:STOCKAGE|}');
  if StoragePage.Values[0] = '' then
    StoragePage.Values[0] := ProposedStorage();

  AddressPage := CreateInputQueryPage(StoragePage.ID, 'Adresse du serveur',
    'Quelle adresse les téléphones et la régie utiliseront-ils ?',
    'L''adresse de ce PC sur le réseau de l''église (proposée ci-dessous ; réservez-la dans votre box pour qu''elle ne change pas). Un nom de domaine se saisit plus tard dans la console, une fois HTTPS en place.');
  AddressPage.Add('Adresse :', False);
  AddressPage.Values[0] := ExpandConstant('{param:ADRESSE|}');
  if AddressPage.Values[0] = '' then
    AddressPage.Values[0] := LanAddress();
end;

{ Une mise à jour ne redemande rien : les réglages existent déjà. }
function ShouldSkipPage(PageID: Integer): Boolean;
begin
  Result := ((PageID = StoragePage.ID) or (PageID = AddressPage.ID)) and not FirstInstall();
end;

function NextButtonClick(CurPageID: Integer): Boolean;
var
  Address: String;
begin
  Result := True;
  if (CurPageID = StoragePage.ID) and (Length(RemoveBackslashUnlessRoot(StoragePage.Values[0])) <= 3) then
    StoragePage.Values[0] := AddBackslash(StoragePage.Values[0]) + 'EECC';
  if CurPageID = AddressPage.ID then
  begin
    Address := Trim(AddressPage.Values[0]);
    if (Pos(' ', Address) > 0) or (Pos('"', Address) > 0) then
    begin
      MsgBox('L''adresse ne contient ni espace ni guillemet.', mbError, MB_OK);
      Result := False;
    end;
  end;
end;

{ Le serveur en marche est arrêté avant de remplacer ses fichiers. }
function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  Code: Integer;
begin
  Result := '';
#ifndef TEST
  Exec(ExpandConstant('{sys}\schtasks.exe'), '/End /TN "EECC Serveur"', '', SW_HIDE, ewWaitUntilTerminated, Code);
  Sleep(3000);
#endif
end;

procedure CurStepChanged(CurStep: TSetupStep);
var
  Code: Integer;
  Parameters, Storage: String;
begin
  if CurStep <> ssPostInstall then
    exit;
  Storage := RemoveBackslashUnlessRoot(StoragePage.Values[0]);
  Parameters := '-NoProfile -ExecutionPolicy Bypass -File "' + ExpandConstant('{app}\setup.ps1') + '"' +
    ' -Donnees "' + DataDir() + '" -Stockage "' + Storage + '" -Adresse "' + Trim(AddressPage.Values[0]) + '"';
  if WizardIsTaskSelected('veille') then
    Parameters := Parameters + ' -PasDeVeille';
#ifdef TEST
  Parameters := Parameters + ' -SansSysteme';
#endif
  WizardForm.StatusLabel.Caption := 'Mise en route du serveur (une à deux minutes)…';
  if not Exec(ExpandConstant('{sys}\WindowsPowerShell\v1.0\powershell.exe'), Parameters, '', SW_HIDE,
    ewWaitUntilTerminated, Code) or (Code <> 0) then
    SuppressibleMsgBox('Les fichiers sont installés, mais la mise en route a échoué.' + #13#10 +
      'Détails : ' + DataDir() + '\logs\installation.log', mbError, MB_OK, IDOK);
end;
