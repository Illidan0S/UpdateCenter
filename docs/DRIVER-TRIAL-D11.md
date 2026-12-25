# D11 · Realtek Ethernet su un solo profilo MSI

**GO per la variante sperimentale locale. NO-GO per la prova fisica.** Sviluppo nella copia 2.1.2 da D10. La build ordinaria senza catalogo ha l’opzione disabilitata. Quella di prova parte sempre con l’opzione spenta. Non è stato attivato il feed di produzione, non è stata emessa una release e non sono state modificate schede del PC.

## Evidenza che delimita l’offerta

Il [Catalogo Microsoft per il sottosistema esatto](https://www.catalog.update.microsoft.com/Search.aspx?q=PCI%5CVEN_10EC%26DEV_8125%26SUBSYS_7E161462) elenca la [voce f846eece per Windows 11 Client 25H2 e successivi](https://www.catalog.update.microsoft.com/ScopedViewInline.aspx?updateid=f846eece-3244-4c22-8c2d-6a311cd98d20). La soglia di build è [26200](https://learn.microsoft.com/en-us/windows/release-health/windows11-release-information). L’app richiede Windows client x64 con processo x64. La build 26320 risultava dal preflight precedente. Il confronto numerico non certifica individualmente una build in anteprima.

| Vincolo | Valore ammesso |
| --- | --- |
| ID hardware, sottosistema e revisione | `PCI\VEN_10EC&DEV_8125&SUBSYS_7E161462&REV_05` |
| Provider e classe | Realtek, Net, singola istanza firmata |
| Origine già osservata | 10.54.1111.2021 · SHA-256 INF `D36693609892E13CC8D0E4938BA109E52FEC83EA8A9B200CC7B3847E692E4657` |
| Destinazione | 10.74.1128.2024 · SHA-256 INF `E565F9AB6A45B1A88AE80782B8F317C010910C7A16E29AE711A1E9AE66D98969` |
| CAB Microsoft | 564009 byte · SHA-256 `5B4A1E0178293C1CAB285E7688EBF81B9F668A9C72D5E6696F0CA2D484F5A275` |
| Sezione AMD64 di destinazione | `RTL8125BGSSTRxOptThrld500.ndi` · servizio rt640x64 |

Il produttore e il provider nella scheda Microsoft sono Realtek. Il campo Company riporta 深圳创盈芯实业有限公司. La fonte dell’offerta è il Catalogo Microsoft. Nessuna approvazione specifica di MSI è stata dedotta dal nome commerciale o dalla scheda madre. Le [specifiche MSI](https://www.msi.com/Motherboard/X670E-GAMING-PLUS-WIFI/Specification) sono un riscontro contestuale. L’associazione al profilo deriva dalla riga esatta nell’INF e dalla corrispondenza dei dati di partenza.

Il CAB contiene solo rt640x64.inf, rt640x64.cat e rt640x64.sys. L’app verifica l’URL senza reindirizzamenti, la dimensione, le impronte del CAB e dei tre membri, la sezione AMD64 e il servizio. Windows verifica INF e SYS rispetto al CAT indicato e al firmatario Microsoft Windows Hardware Compatibility Publisher. La verifica di revoca usa la cache locale. Nessun programma di installazione del produttore viene eseguito. L’estrazione usa expand.exe di System32 dopo la verifica del CAB, in una cartella privata.

La [pubblicazione di confronto attribuita a Realtek](https://www.catalog.update.microsoft.com/ScopedViewInline.aspx?updateid=229768f1-0bc0-44b1-bb32-077c4500cb0a) ha versione uguale ma file differenti. Il modello AMD64 esatto e le sezioni di installazione per questa revisione coincidono. Windows ha riconosciuto il SYS scelto anche come membro del CAT di confronto. Questo controllo supplementare non sostituisce la verifica del CAT del pacchetto da installare. La voce di confronto non è una seconda fonte abilitata.

La [pubblicazione Realtek 10.54 di riferimento](https://www.catalog.update.microsoft.com/ScopedViewInline.aspx?updateid=305ead9f-12fd-4e76-80f6-b58b4b220477) contiene un INF con la stessa impronta del preflight. Espone il modello per DEV_8125 e REV_05 nella sezione RTL8125BG.ndi. Questo file è stato usato solo per simulare l’esportazione. Il catalogo di recupero viene dal pacchetto salvato, mai da una ricerca online. Non sono state confrontate le copie di CAT e SYS installate sul PC di prova.

## Comportamento e limiti

- In **Driver e chipset**, l’utente attiva la prova per una sola sessione, ripete la scansione e seleziona un solo driver. Servono riepilogo, conferma esplicita e consenso locale monouso. Nessuna preselezione e nessun percorso LAN. Un conflitto con Windows Update o una sua scansione incompleta bloccano l’offerta diretta.
- L’ID parziale, una revisione o un sottosistema diversi, lo stesso nome con un’altra impronta iniziale, una seconda istanza e un provider estraneo non sono accettati. L’INF ha 12115 modelli AMD64. L’inventario completo dei modelli è usato per escludere conflitti. Solo l’ID previsto può ricevere l’offerta.
- Nel CAB non ci sono INF di classe Extension. Prima della modifica l’app verifica possibili estensioni OEM esterne, dispositivi figli e ambiguità. Un’incertezza blocca la modifica. Non sono stati letti gli INF del PC in D11.
- Restano i controlli [D9 sul backup e sul recupero](DRIVER-RECOVERY-D9.md) e le garanzie [D10 su associazione, rete e riavvio](DRIVER-TRIAL-D10.md). Servono alimentazione di rete, spazio libero, interfaccia alternativa e pacchetto precedente esportato e verificato. Il limite di 4 MiB sugli INF grandi vale solo per le due impronte fissate. Il nome pubblicato oemN.inf può cambiare.
- SetupAPI deve restituire un solo candidato compatibile, con provider, sezione, percorso e versione attesi. L’INF contiene anche righe generiche. Se Windows espone più candidati la procedura si ferma. Un pacchetto già preparato può restare nel Driver Store. Non si rimuove o forza alcun driver. Il recupero manuale può essere bloccato per lo stesso motivo.
- Si riportano separatamente presenza nello store, associazione effettiva alla stessa istanza con INF e impronta corretti, stato PnP, collegamento locale e riavvio. La verifica passiva non prova accesso Internet o continuità del servizio. Dopo una lettura differita inconcludente la verifica si chiude. Solo una nuova richiesta di riavvio rilevata durante tale lettura ammette un’ultima osservazione dopo un avvio confermato.

## Riproduzione isolata

Da una copia locale con SDK 10.0.405, PowerShell 7.6 e dipendenze ripristinate, su Windows 11 client x64 25H2 o successivo. Compilare in sequenza. Non eseguire il programma di test senza argomenti. La chiave privata della prova P-256 resta solo in memoria e il documento dura al massimo 24 ore. I due profili di prova e il feed di produzione non possono essere combinati.

```powershell
$trial = Join-Path $env:TEMP ([guid]::NewGuid().ToString('N'))
.\scripts\New-RealtekDriverTrial.ps1 -Directory $trial
$pin = Get-Content -Raw (Join-Path $trial 'public.txt')
$cat = Join-Path $trial 'trial.json'
dotnet build UpdateCenter.sln -c Release --no-restore "-p:UpdateCenterRealtekTrialKey=$pin" "-p:UpdateCenterRealtekTrialCatalog=$cat"
if ($LASTEXITCODE) { throw 'Build' }
$test = '.\Tests\UpdateCenter.SmokeTests\bin\RealtekTrial\Release\net10.0-windows10.0.17763.0\win-x64\UpdateCenter.SmokeTests.exe'
foreach ($mode in '--realtek-trial','--realtek-profile','--driver-safety-layout') {
    & $test $mode
    if ($LASTEXITCODE) { throw $mode }
}
```

Per le prove sui file, passare al medesimo eseguibile `--realtek-cab <cab-destinazione>` e `--realtek-backup-files <cartella-origine> <cartella-destinazione> <cartella-confronto>`. Ogni cartella deve contenere i tre file del relativo CAB verificato. I test usano un trasporto simulato sui byte Microsoft e un esportatore che copia solo i tre file della fixture. La prova non avvia il programma installato o un installer. In una build ordinaria, senza proprietà di prova, usare `--realtek-unconfigured` per verificare il blocco all’ingresso.

## Prima di una prova reale

Nell’ultimo preflight autorizzato la Realtek era l’unica connessione attiva. In D11 non è stato riesaminato il PC. Occorrono un’autorizzazione specifica per Realtek, una console locale accessibile e una seconda connessione realmente funzionante e provata indipendentemente da Ethernet. Occorre rivalutare anche i segnali di riavvio, le eventuali estensioni, l’alternativa Windows Update, il backup effettivo e la disponibilità di una fonte OEM offline. Se manca un requisito non procedere. Una prova fisica e il recupero richiedono consenso separato dal lavoro software.
