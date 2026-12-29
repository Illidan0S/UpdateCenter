[CmdletBinding()]
param(
    [switch]$NoRestore,
    [string]$OutputDirectory
)

$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path -Parent $MyInvocation.MyCommand.Path
$project = Join-Path $projectRoot 'UpdateCenter.csproj'
. (Join-Path $projectRoot 'scripts\BuildPaths.ps1')
$output = Resolve-BuildDirectory $projectRoot $OutputDirectory 'Portable'
$projectXml = [xml](Get-Content -LiteralPath $project -Raw)
$versionNode = $projectXml.SelectSingleNode('/Project/PropertyGroup/Version')
$packageVersion = if ($null -ne $versionNode) { $versionNode.InnerText.Trim() } else { '' }
if ($packageVersion -notmatch '^\d+\.\d+\.\d+$') {
    throw 'La versione del progetto deve usare il formato MAJOR.MINOR.PATCH.'
}

$dotnetCommand = Get-Command dotnet.exe -ErrorAction SilentlyContinue
if ($null -eq $dotnetCommand) {
    throw '.NET SDK 10 non trovato. Esegui CREA-EXE.bat.'
}

# La CLI cerca global.json a partire dalla directory di lavoro.
Push-Location -LiteralPath $projectRoot
try {
    $versionText = & $dotnetCommand.Source --version
    if ($LASTEXITCODE -ne 0) {
        throw 'Serve .NET SDK 10 stabile come indicato in global.json. Esegui CREA-EXE.bat.'
    }
    Write-Host "Compilazione Update Center con .NET SDK $versionText..." -ForegroundColor Cyan

    New-BuildDirectory $output
    if (-not $NoRestore) {
        & $dotnetCommand.Source restore $project --runtime win-x64 -p:Configuration=Release
        if ($LASTEXITCODE -ne 0) { throw 'Ripristino dei componenti .NET non riuscito.' }
    }

    & $dotnetCommand.Source publish $project `
        -m:1 -p:UseSharedCompilation=false `
        --configuration Release `
        --runtime win-x64 `
        --self-contained true `
        --no-restore `
        --output $output `
        -p:PublishSingleFile=true `
        -p:IncludeNativeLibrariesForSelfExtract=true `
        -p:PublishTrimmed=false
    if ($LASTEXITCODE -ne 0) { throw 'Compilazione non riuscita.' }
} finally {
    Pop-Location
}

$exe = Join-Path $output 'UpdateCenter.exe'
if (-not (Test-Path $exe)) {
    throw 'La compilazione non ha prodotto UpdateCenter.exe.'
}

$readme = @"
UPDATE CENTER $packageVersion

COMPATIBILITA
- Destinazione tecnica Windows x64 dalla build 17763. Il pacchetto include .NET 10 Desktop.
- Per la versione $packageVersion consulta le note di rilascio per i sistemi verificati.
- Le release stabili di Windows 11 e le edizioni Windows 10 LTSC elencate da Microsoft per .NET 10 restano da validare per la versione $packageVersion.
- Per gli aggiornamenti software automatici serve App Installer. Sono ammessi WinGet v1.29.290, v1.30.300 e v1.30.310, oltre alle patch stabili successive a 1.29.290 del ramo 1.29 e a 1.30.310 del ramo 1.30 che superano i controlli dei comandi sul PC.
- Il collaudo delle migrazioni usa profili isolati. Avvio interattivo, UAC, installazione e recupero dei driver richiedono prove fisiche.

1. Avvia UpdateCenter.exe.
2. Premi "Avvia scansione".
3. Controlla la selezione. I comandi per gli aggiornamenti standard agiscono solo sulle righe visibili.
4. Premi "Rivedi selezione" e conferma il riepilogo. Windows chiede l'elevazione UAC quando necessaria.

Le fonti includono WinGet, Windows/Microsoft Update e i metadati verificati dei produttori.
I runtime condivisi vengono mostrati negli Aggiornamenti con il filtro Runtime.
Per le GPU NVIDIA puoi aprire NVIDIA App se installata e verificata. In alternativa trovi la pagina ufficiale.
La scansione principale controlla i dischi. Ogni unità fisica occupa una riga con i volumi associati e il riepilogo esclude le unità USB.
Update Center non installa utility come Intel DSA, MSI Center, NVIDIA App o strumenti simili.
In questa versione il catalogo dei produttori non offre installazioni dirette.
I profili supportati consentono il confronto o la verifica locale. In Strumenti > Hardware puoi controllare separatamente gli aggiornamenti di Windows.
BIOS e firmware restano esclusi dall'installazione automatica.
"@
Set-Content -Path (Join-Path $output 'LEGGIMI.txt') -Value $readme -Encoding UTF8

Write-Host "`nOperazione completata: $exe" -ForegroundColor Green
