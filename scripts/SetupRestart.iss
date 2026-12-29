const
  RestartQueryProcess = $1000;
  RestartCreateProcessAccess = $0080;
  RestartTokenDuplicate = $0002;
  RestartTokenSession = 12;
  RestartTokenElevation = 20;
  RestartTokenIntegrity = 25;
  RestartParentProcessAttribute = $00020000;
  RestartExtendedStartup = $00080000;
  RestartSuspended = $00000004;
  RestartUnicodeEnvironment = $00000400;
  RestartAfterSetupArgument = '--after-setup';

type
  TRestartProcessInformation = record
    ProcessHandle, ThreadHandle: UINT_PTR;
    ProcessId, ThreadId: Cardinal;
  end;

function RestartGetShellWindow: UINT_PTR;
  external 'GetShellWindow@user32.dll stdcall';
function RestartGetWindowProcess(Window: UINT_PTR; var ProcessId: Cardinal): Cardinal;
  external 'GetWindowThreadProcessId@user32.dll stdcall';
function RestartOpenProcess(Access: Cardinal; Inherit: Integer; ProcessId: Cardinal): UINT_PTR;
  external 'OpenProcess@kernel32.dll stdcall';
function RestartImageName(Process: UINT_PTR; Flags: Cardinal; Name: String; var Count: Cardinal): Integer;
  external 'QueryFullProcessImageNameW@kernel32.dll stdcall';
function RestartReadTokenDword(Token: UINT_PTR; InfoClass: Cardinal; var Value: Cardinal;
  BufferSize: Cardinal; var ReturnedSize: Cardinal): Integer;
  external 'GetTokenInformation@advapi32.dll stdcall';
function RestartSidCount(Sid: UINT_PTR): UINT_PTR;
  external 'GetSidSubAuthorityCount@advapi32.dll stdcall';
function RestartSidAuthority(Sid: UINT_PTR; Index: Cardinal): UINT_PTR;
  external 'GetSidSubAuthority@advapi32.dll stdcall';
procedure RestartReadByte(var Destination: Byte; Source: UINT_PTR; Size: UINT_PTR);
  external 'RtlMoveMemory@kernel32.dll stdcall';
procedure RestartReadCardinal(var Destination: Cardinal; Source: UINT_PTR; Size: UINT_PTR);
  external 'RtlMoveMemory@kernel32.dll stdcall';
procedure RestartWriteCardinal(Destination: UINT_PTR; var Value: Cardinal; Size: UINT_PTR);
  external 'RtlMoveMemory@kernel32.dll stdcall';
procedure RestartWritePointer(Destination: UINT_PTR; var Value: UINT_PTR; Size: UINT_PTR);
  external 'RtlMoveMemory@kernel32.dll stdcall';
function RestartAllocate(Flags: Cardinal; Size: UINT_PTR): UINT_PTR;
  external 'LocalAlloc@kernel32.dll stdcall';
function RestartInitializeAttributes(List: UINT_PTR; Count, Flags: Cardinal; var Size: UINT_PTR): Integer;
  external 'InitializeProcThreadAttributeList@kernel32.dll stdcall';
procedure RestartDeleteAttributes(List: UINT_PTR);
  external 'DeleteProcThreadAttributeList@kernel32.dll stdcall';
function RestartSetAttribute(List: UINT_PTR; Flags: Cardinal; Attribute: UINT_PTR;
  var Value: UINT_PTR; Size, OldValue, ReturnSize: UINT_PTR): Integer;
  external 'UpdateProcThreadAttribute@kernel32.dll stdcall';
function RestartGetEnvironment(var Environment: UINT_PTR; Token: UINT_PTR; Inherit: Integer): Integer;
  external 'CreateEnvironmentBlock@userenv.dll stdcall';
function RestartFreeEnvironment(Environment: UINT_PTR): Integer;
  external 'DestroyEnvironmentBlock@userenv.dll stdcall';
function RestartCreateProcess(Path, CommandLine: String; ProcessSecurity, ThreadSecurity: UINT_PTR;
  Inherit: Integer; Flags: Cardinal; Environment: UINT_PTR; Directory: String;
  StartupInfo: UINT_PTR; var Information: TRestartProcessInformation): Integer;
  external 'CreateProcessW@kernel32.dll stdcall';
function RestartResume(Thread: UINT_PTR): Cardinal;
  external 'ResumeThread@kernel32.dll stdcall';
function RestartTerminate(Process: UINT_PTR; ExitCode: Cardinal): Integer;
  external 'TerminateProcess@kernel32.dll stdcall';

function RestartIsMediumToken(Token: UINT_PTR): Boolean;
var
  Elevated, Returned, Level: Cardinal;
  LabelBuffer: TTokenUserBuffer;
  CountPointer, LevelPointer: UINT_PTR;
  Count: Byte;
begin
  Result := False;
  if (RestartReadTokenDword(Token, RestartTokenElevation, Elevated, SizeOf(Elevated), Returned) = 0) or
     (Returned <> SizeOf(Elevated)) or (Elevated <> 0) then Exit;
  if not ReadTokenUser(Token, RestartTokenIntegrity, LabelBuffer, SizeOf(LabelBuffer), Returned) or
     (LabelBuffer.UserSid = 0) then Exit;
  CountPointer := RestartSidCount(LabelBuffer.UserSid);
  if CountPointer = 0 then Exit;
  RestartReadByte(Count, CountPointer, SizeOf(Count));
  if Count = 0 then Exit;
  LevelPointer := RestartSidAuthority(LabelBuffer.UserSid, Count - 1);
  if LevelPointer = 0 then Exit;
  RestartReadCardinal(Level, LevelPointer, SizeOf(Level));
  Result := (Level >= $2000) and (Level < $3000);
end;

function RestartSameInteractiveUser(ReferenceToken, CandidateToken: UINT_PTR): Boolean;
var
  ReferenceUser, CandidateUser: TTokenUserBuffer;
  ReferenceSession, CandidateSession, Returned: Cardinal;
begin
  Result := False;
  if not RestartIsMediumToken(CandidateToken) then Exit;
  if (RestartReadTokenDword(ReferenceToken, RestartTokenSession, ReferenceSession, SizeOf(ReferenceSession), Returned) = 0) or
     (Returned <> SizeOf(ReferenceSession)) or (ReferenceSession = 0) then Exit;
  if (RestartReadTokenDword(CandidateToken, RestartTokenSession, CandidateSession, SizeOf(CandidateSession), Returned) = 0) or
     (Returned <> SizeOf(CandidateSession)) or (CandidateSession <> ReferenceSession) then Exit;
  if not ReadTokenUser(ReferenceToken, TokenUserInformation, ReferenceUser, SizeOf(ReferenceUser), Returned) or
     not ReadTokenUser(CandidateToken, TokenUserInformation, CandidateUser, SizeOf(CandidateUser), Returned) or
     (ReferenceUser.UserSid = 0) or (CandidateUser.UserSid = 0) then Exit;
  Result := EqualSid(ReferenceUser.UserSid, CandidateUser.UserSid);
end;

function RestartHasMediumSetupToken: Boolean;
var
  Token: UINT_PTR;
begin
  Result := False;
  if not OpenProcessToken(CurrentProcessHandle, TokenQuery, Token) then Exit;
  try
    Result := RestartSameInteractiveUser(Token, Token);
  finally
    CloseNativeHandle(Token);
  end;
end;

function RestartFromExplorer(const Executable, Directory: String): Boolean;
var
  SetupToken, Explorer, ExplorerToken, ChildToken, Desktop, Environment,
    Attributes, AttributeSize, StartupInfo, PointerWidth: UINT_PTR;
  ExplorerId, CurrentExplorerId, PathLength, StartupSize: Cardinal;
  AttributesInitialized, Resumed: Boolean;
  ExplorerPath: String;
  Child: TRestartProcessInformation;
begin
  Result := False;
  Desktop := RestartGetShellWindow;
  if (Desktop = 0) or (RestartGetWindowProcess(Desktop, ExplorerId) = 0) or (ExplorerId = 0) then Exit;
  if not OpenProcessToken(CurrentProcessHandle, TokenQuery, SetupToken) then Exit;
  Explorer := 0;
  ExplorerToken := 0;
  ChildToken := 0;
  Environment := 0;
  Attributes := 0;
  StartupInfo := 0;
  Child.ProcessHandle := 0;
  Child.ThreadHandle := 0;
  AttributesInitialized := False;
  Resumed := False;
  try
    Explorer := RestartOpenProcess(RestartQueryProcess or RestartCreateProcessAccess, 0, ExplorerId);
    if Explorer = 0 then Exit;
    PathLength := 32768;
    ExplorerPath := StringOfChar(#0, PathLength);
    if (RestartImageName(Explorer, 0, ExplorerPath, PathLength) = 0) or
       (CompareText(Copy(ExplorerPath, 1, PathLength), ExpandConstant('{win}\explorer.exe')) <> 0) or
       not OpenProcessToken(Explorer, TokenQuery or RestartTokenDuplicate, ExplorerToken) or
       not RestartSameInteractiveUser(SetupToken, ExplorerToken) then Exit;
    if RestartGetEnvironment(Environment, ExplorerToken, 0) = 0 then Exit;

    AttributeSize := 0;
    RestartInitializeAttributes(0, 1, 0, AttributeSize);
    if (AttributeSize = 0) or (AttributeSize > 16384) then Exit;
    Attributes := RestartAllocate($40, AttributeSize);
    if (Attributes = 0) or (RestartInitializeAttributes(Attributes, 1, 0, AttributeSize) = 0) then Exit;
    AttributesInitialized := True;
    PointerWidth := SizeOf(Explorer);
    if RestartSetAttribute(Attributes, 0, RestartParentProcessAttribute, Explorer, PointerWidth, 0, 0) = 0 then Exit;
    // STARTUPINFOEXW uses native pointer alignment (72 bytes on x86, 112 on x64).
    if PointerWidth = 4 then StartupSize := 72
    else if PointerWidth = 8 then StartupSize := 112
    else Exit;
    StartupInfo := RestartAllocate($40, StartupSize);
    if StartupInfo = 0 then Exit;
    RestartWriteCardinal(StartupInfo, StartupSize, SizeOf(StartupSize));
    RestartWritePointer(StartupInfo + StartupSize - PointerWidth, Attributes, PointerWidth);
    if (RestartGetShellWindow <> Desktop) or (RestartGetWindowProcess(Desktop, CurrentExplorerId) = 0) or
       (CurrentExplorerId <> ExplorerId) then Exit;

    // No application code runs before we verify the token assigned by Windows.
    if RestartCreateProcess(Executable, '"' + Executable + '" ' + RestartAfterSetupArgument, 0, 0, 0,
         RestartExtendedStartup or RestartSuspended or RestartUnicodeEnvironment, Environment,
         Directory, StartupInfo, Child) = 0 then Exit;
    if not OpenProcessToken(Child.ProcessHandle, TokenQuery, ChildToken) or
       not RestartSameInteractiveUser(SetupToken, ChildToken) then Exit;
    Resumed := RestartResume(Child.ThreadHandle) = 1;
    Result := Resumed;
  finally
    if ChildToken <> 0 then CloseNativeHandle(ChildToken);
    if (Child.ProcessHandle <> 0) and not Resumed then RestartTerminate(Child.ProcessHandle, 1);
    if Child.ThreadHandle <> 0 then CloseNativeHandle(Child.ThreadHandle);
    if Child.ProcessHandle <> 0 then CloseNativeHandle(Child.ProcessHandle);
    if StartupInfo <> 0 then FreeSecurityDescriptor(StartupInfo);
    if AttributesInitialized then RestartDeleteAttributes(Attributes);
    if Attributes <> 0 then FreeSecurityDescriptor(Attributes);
    if Environment <> 0 then RestartFreeEnvironment(Environment);
    if ExplorerToken <> 0 then CloseNativeHandle(ExplorerToken);
    if Explorer <> 0 then CloseNativeHandle(Explorer);
    CloseNativeHandle(SetupToken);
  end;
end;
