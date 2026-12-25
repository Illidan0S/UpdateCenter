# D10 · Prova controllata dei driver di rete Intel

La build ordinaria senza catalogo ha la prova disabilitata. Per la prova si compila una variante locale che incorpora un catalogo firmato con una chiave effimera. All’avvio l’opzione è sempre spenta. Non viene salvata nelle impostazioni. Nessuna chiave di produzione, offerta Bluetooth, modifica all’agente LAN o attivazione generale. Se il controllo fallisce, restano disponibili Windows Update e il supporto del produttore del PC. Non parte un secondo installer.

## Perimetro

Sono ammessi al massimo un profilo Wi-Fi e uno Ethernet. Il nome della scheda non basta. Servono l’ID PCI con sottosistema esatto, una sola istanza compatibile, il profilo D8 previsto per sistema e revisione, una versione precedente e un driver di rete Intel firmato. Le regole dell’app restano vincolanti anche con un catalogo firmato. Si procede con un solo aggiornamento alla volta.

| Pacchetto x64 | Ambito previsto | Destinazione |
| --- | --- | --- |
| Wi-Fi 24.90.0 | Sottosistemi AX210 e AX211 ammessi da D8 su Windows 10/11 compatibile | Netwtw6e.inf · 24.90.0.3 |
| Ethernet 31.3 | I225-V nelle revisioni ammesse o I226-V, Windows 11 compatibile | e2fn.inf · 2.1.5.12 |

I due ZIP già esaminati in D8 contengono 2 e 72 INF. Nel controllo statico D10 nessuno risulta di classe Extension. Nei due INF scelti il provider è Intel e non risulta una direttiva CopyINF. Questo dato riguarda solo gli archivi esaminati.

Sul sistema di destinazione si considerano anche gli [INF di estensione](https://learn.microsoft.com/en-us/windows-hardware/drivers/install/using-an-extension-inf-file) pubblicati come oemN.inf. Si confrontano i modelli dichiarati, comprese le sezioni per altre versioni del sistema, con gli ID hardware e compatibili. Il rilevamento è prudenziale. Una possibile corrispondenza, un dispositivo figlio, dati mancanti o un inventario ambiguo impediscono la modifica. Possono essere esclusi anche casi innocui. Il controllo non identifica con certezza quali estensioni siano attive e il backup del pacchetto base non comprende eventuali personalizzazioni separate.

## Riproduzione offline su dati sintetici

Dalla radice della copia isolata, dopo il ripristino delle dipendenze già presenti in cache, usare PowerShell 7.6 e l’SDK del progetto. I due ID sotto sono esempi per il test. Non identificano il computer dell’utente. Il comando crea una cartella nuova in TEMP, firma un documento di prova valido 24 ore e conserva solo i dati pubblici e il documento. Lo script rilascia l’oggetto della chiave privata senza esportarla. La verifica della scadenza dipende dall’orologio locale.

```powershell
$trial = Join-Path $env:TEMP ([guid]::NewGuid().ToString('N'))
.\scripts\New-IntelDriverTrial.ps1 -Directory $trial -WifiHardwareId 'PCI\VEN_8086&DEV_2725&SUBSYS_00208086' -EthernetHardwareId 'PCI\VEN_8086&DEV_125C&SUBSYS_00008086'
$pin = Get-Content -Raw (Join-Path $trial 'public.txt')
$cat = Join-Path $trial 'trial.json'
dotnet build UpdateCenter.sln -c Release --no-restore --no-incremental "-p:UpdateCenterIntelTrialKey=$pin" "-p:UpdateCenterIntelTrialCatalog=$cat"
if ($LASTEXITCODE) { throw 'Build' }
$test = '.\Tests\UpdateCenter.SmokeTests\bin\IntelTrial\Release\net10.0-windows10.0.17763.0\win-x64\UpdateCenter.SmokeTests.exe'
foreach ($mode in '--intel-trial','--intel-outcomes','--driver-safety-layout','--deferred-driver') {
    & $test $mode
    if ($LASTEXITCODE) { throw $mode }
}
dotnet build UpdateCenter.sln -c Release --no-restore --no-incremental
if ($LASTEXITCODE) { throw 'Build' }
$test = '.\Tests\UpdateCenter.SmokeTests\bin\Release\net10.0-windows10.0.17763.0\win-x64\UpdateCenter.SmokeTests.exe'
foreach ($mode in '--intel-unconfigured','--intel-outcomes','--driver-experimental','--driver-binding','--driver-extensions','--driver-network-guard','--driver-backup','--driver-restore','--deferred-driver','--driver-policy','--intel-connectivity','--driver-feed','--driver-safety-layout','--runner-consent','--unified-consent','--pause-safety','--cancel-safety') {
    & $test $mode
    if ($LASTEXITCODE) { throw $mode }
}
```

Le prove WPF usano il pannello effettivo in memoria, il gestore del clic e la scansione del modello di vista con inventario simulato. Il consenso è simulato. La build ordinaria deve proporre zero offerte dirette. La variante con questi due ID deve proporne due solo per le istanze esatte. La compilazione di prova esclude il canale di produzione e usa cartelle bin e obj dedicate sotto IntelTrial per l’app e il progetto smoke. Si possono confrontare TargetPath e IntermediateOutputPath con `dotnet msbuild UpdateCenter.csproj -p:Configuration=Release -getProperty:TargetPath,IntermediateOutputPath` con e senza le due proprietà di prova. Non distribuire questa variante.

## Criteri dell’esito

1. **Backup e preparazione.** Restano i vincoli di [D9](DRIVER-RECOVERY-D9.md), inclusi consenso locale, alimentazione di rete, spazio e interfaccia alternativa. L’app verifica il pacchetto salvato. Confronta il file INF in ingresso, quello pubblicato e quello nel [Driver Store](https://learn.microsoft.com/en-us/windows/win32/api/setupapi/nf-setupapi-setupgetinfdriverstorelocationw). La presenza può essere preesistente. Se la prova si ferma dopo questo punto il pacchetto può restare nello store.
2. **Associazione.** Si richiede un solo candidato per l’istanza autorizzata. Prima della chiamata si ricontrollano i requisiti. Il ritorno di [DiInstallDevice](https://learn.microsoft.com/en-us/windows/win32/api/newdev/nf-newdev-diinstalldevice) non prova l’attivazione. Si rileggono istanza, firma, provider, versione, nome OEM e SHA-256 dell’INF attivo. In una verifica differita si verifica l’INF allora attivo e non si presume di avere osservato lo staging.
3. **Funzionamento.** Servono stato PnP 0 e riscontro passivo di collegamento configurato sulla stessa scheda. Un esito incerto resta da verificare. Anche un riscontro positivo non prova traffico Internet, prestazioni o stabilità.
4. **Riavvio.** La richiesta nativa o il codice PnP 14 sospendono il giudizio. Nessun riavvio automatico. Se la scheda segnala il codice 14 si rinvia anche il recupero. Per i due profili Intel è prevista una sola verifica differita in lettura. Solo se questa scopre per la prima volta un riavvio richiesto è ammessa un’ultima osservazione dopo un avvio di Windows confermato. Se il riscontro resta inconcludente, la cronologia conserva l’esito non verificato e il piano in sospeso viene eliminato. Nessun ritentativo di installazione automatico.

Il recupero è separato e manuale. **Driver e chipset → Recupera driver → Verifica backup** resta disponibile anche con la prova spenta. Un ripristino viene proposto soltanto per la destinazione identificata. Richiede una conferma distinta. Una simulazione riuscita non garantisce il recupero fisico. Se la scheda sparisce o il pacchetto non è riconoscibile occorre assistenza del produttore.

## Una sola prova fisica, dopo autorizzazione separata

Scegliere una singola scheda AX210 ammessa, con un driver precedente, console locale e collegamento Ethernet indipendente già funzionante. Usare il solo ID esatto autorizzato nel catalogo temporaneo. Preparare una fonte di recupero OEM accessibile offline. Se manca un requisito o se Windows Update offre già la soluzione preferita, fermarsi senza forzare l’offerta.

In **Driver e chipset** abilitare la prova per la sessione, ripetere la scansione e selezionare solo quella scheda. Controllare identità, versione e avvertenze nel riepilogo. Dopo conferma esplicita, registrare backup verificato, stato dello store, associazione, PnP, collegamento della scheda e richiesta di riavvio. Confrontare il risultato con Gestione dispositivi e verificare una connessione tramite la scheda scelta, distinguendola dalla rete alternativa. Fermarsi al primo veto o esito incerto. Nessun secondo tentativo, riavvio o ripristino senza una sua autorizzazione. L’esito vale per la sola combinazione provata.
