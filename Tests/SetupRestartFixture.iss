#ifndef ProbeDirectory
  #error ProbeDirectory must be an isolated test directory
#endif

[Setup]
AppName=Update Center restart test
AppVersion=1.0
PrivilegesRequired=lowest
CreateAppDir=no
Uninstallable=no
UsePreviousAppDir=no
OutputBaseFilename=SetupRestartFixture

[Code]
const
  TokenQuery = $0008;
  TokenUserInformation = 1;
type
  TTokenUserBuffer = record
    UserSid: UINT_PTR;
    Remaining: array[0..95] of Byte;
  end;
function CurrentProcessHandle: UINT_PTR;
  external 'GetCurrentProcess@kernel32.dll stdcall';
function OpenProcessToken(ProcessHandle: UINT_PTR; Access: Cardinal; var Token: UINT_PTR): Boolean;
  external 'OpenProcessToken@advapi32.dll stdcall';
function ReadTokenUser(Token: UINT_PTR; InfoClass: Cardinal; var Buffer: TTokenUserBuffer;
  BufferSize: Cardinal; var ReturnedSize: Cardinal): Boolean;
  external 'GetTokenInformation@advapi32.dll stdcall';
function EqualSid(LeftSid, RightSid: UINT_PTR): Boolean;
  external 'EqualSid@advapi32.dll stdcall';
function FreeSecurityDescriptor(Descriptor: UINT_PTR): UINT_PTR;
  external 'LocalFree@kernel32.dll stdcall';
function CloseNativeHandle(Handle: UINT_PTR): Boolean;
  external 'CloseHandle@kernel32.dll stdcall';

#include "..\scripts\SetupRestart.iss"

function InitializeSetup: Boolean;
var
  Directory: String;
  Negative: Boolean;
  Elevated, Returned: Cardinal;
  SetupToken: UINT_PTR;
begin
  // Return False on every path. This fixture has no installation actions.
  Result := False;
  Directory := '{#ProbeDirectory}';
  if not OpenProcessToken(CurrentProcessHandle, TokenQuery, SetupToken) then Exit;
  try
    if (RestartReadTokenDword(SetupToken, RestartTokenElevation, Elevated,
      SizeOf(Elevated), Returned) = 0) or (Returned <> SizeOf(Elevated)) then Exit;
    SaveStringToFile(AddBackslash(Directory) + 'setup-elevation.txt', IntToStr(Elevated), False);
  finally
    CloseNativeHandle(SetupToken);
  end;
  Negative := not RestartSameInteractiveUser(0, 0) and
    not RestartFromExplorer(AddBackslash(Directory) + 'missing.exe', Directory);
  if Negative and RestartFromExplorer(AddBackslash(Directory) + 'RestartProbe.exe', Directory) then
    SaveStringToFile(AddBackslash(Directory) + 'setup-result.txt', 'passed', False)
  else
    SaveStringToFile(AddBackslash(Directory) + 'setup-result.txt', 'rejected', False);
end;
