; Only a PE with the target version, for offline handoff tests. No payload, no
; update handler and a different AppId. It cannot satisfy check_setup_identity.
[Setup]
AppId=UpdateCenter.OfflineFixture.213
AppName=Update Center offline fixture
AppVersion=2.1.3
VersionInfoVersion=2.1.3.0
VersionInfoProductVersion=2.1.3
VersionInfoDescription=Offline fixture only
OutputBaseFilename=OfflineSetupFixture
PrivilegesRequired=lowest
CreateAppDir=no
Uninstallable=no
UsePreviousAppDir=no
CloseApplications=no
SetupLogging=no

[Code]
function InitializeSetup(): Boolean;
begin
  Result := False;
end;
