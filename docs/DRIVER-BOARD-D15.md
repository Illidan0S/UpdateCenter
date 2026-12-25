# D15 · Audio e connessioni wireless

**GO per il riconoscimento e la verifica locale dei tre driver osservati. NO-GO per aggiornamento e recupero reali.** Risultati del 24 dicembre 2026 sulla copia 2.1.2 da D14.

## Come leggere la scheda

In **Driver e chipset** la scheda **Audio e connessioni wireless** appare solo per i profili con riscontri sufficienti. Espandere **Driver e verifica locale** e premere **Verifica file di base**. Ogni riga ha un esito indipendente. Il risultato 3/3 riguarda i file dei tre driver di base già presenti all’ultima scansione. Restano da provare il funzionamento fisico e il recupero. Una nuova scansione azzera gli esiti e invalida le verifiche precedenti. Il codice PnP 14 segnala un riavvio richiesto e blocca i pulsanti.

La verifica usa file locali e cataloghi firmati. Il pulsante [Apri supporto MSI](https://www.msi.com/Motherboard/X670E-GAMING-PLUS-WIFI/support) apre la pagina della scheda madre solo su richiesta. Il riferimento riguarda la scheda e non certifica l’origine della radio USB. La scheda non effettua ricerche sul web, non aggiunge attività alla coda, non cambia la selezione, non apre installer e non attiva le radio. Le decisioni autonome di Windows Update restano invariate.

## Perimetro riconosciuto

Windows 11 client x64 build 26320, Micro-Star International Co., Ltd., MS-7E16, X670E GAMING PLUS WIFI (MS-7E16) 1.0, AMD Ryzen 7 7800X3D. La [specifica MSI](https://www.msi.com/Motherboard/X670E-GAMING-PLUS-WIFI/Specification) descrive la dotazione di progetto. L’identificazione parte dalle funzioni effettivamente associate in Windows. Per ciascuna servono un’istanza univoca, ID hardware completi e coerenti, classe, descrizione, provider, versione, stato PnP, firma segnalata da Windows e impronta SHA-256 dell’INF pubblicato. Gli ID compatibili possono escludere un profilo. Le istanze ambigue, anche senza driver, non autorizzano il riconoscimento. Un dispositivo assente o diverso non viene dedotto dagli altri due.

| Funzione | ID osservato con revisione | INF pubblicato e file nello store | Versione del driver |
|---|---|---|---|
| Codec Realtek ALC897, MEDIA | `HDAUDIO\FUNC_01&VEN_10EC&DEV_0897&SUBSYS_1462EE16&REV_1005` | `oem4.inf` → `hdxmsi.inf`, `RTKVHD64.sys` | 6.0.9768.1 |
| MediaTek RZ616 Wi-Fi 6E 160MHz, NET | `PCI\VEN_14C3&DEV_0616&SUBSYS_061614C3&REV_00` | `oem56.inf` → `mtkwl6ex.inf`, `mtkwl6ex.sys` | 3.4.0.1063 |
| Generic Bluetooth Radio, BLUETOOTH | `USB\VID_0A12&PID_0001&REV_5276` | `bth.inf`, `BTHUSB.SYS` | Microsoft 10.0.26100.10270 |

Gli alias OEM sono quelli rilevati il 24 dicembre. Il programma risolve l’alias della scansione corrente. L’ID di istanza USB contiene VID e PID, la revisione è nell’elenco degli ID hardware. Nell’inventario di prova i suffissi univoci delle tre istanze sono stati sostituiti da QA0, QA1 e QA2. PnP 0 e firma dichiarata per tutte e tre le associazioni iniziali. Nessuna prova di nuova associazione dopo un intervento.

### Audio integrato

Windows associa il codec a Realtek Semiconductor Corp. con INF del 3 dicembre 2024. Il modello base e l’estensione MSI indicano il sottosistema 1462EE16 senza revisione. Audio display NVIDIA e AMD, endpoint USB, audio virtuale e componenti software restano distinti. La [voce Microsoft del 9 gennaio 2024](https://www.catalog.update.microsoft.com/ScopedViewInline.aspx?updateid=fe434a66-d8dd-4ef2-8892-e24ca910c7dd) riporta 6.0.9629.1 per il medesimo sottosistema, x64, Windows 11 client 22H2 e successivi. È un riferimento più vecchio. Nessun downgrade e nessuna conclusione sull’ultima versione disponibile.

Nell’osservazione locale in sola lettura Windows ha elencato `oem152.inf` fra le estensioni del codec. Il relativo `hdx_msiext_rtk.inf` 6.0.9768.1 dichiara `ExtensionId {C3A63EDD-2D27-4B66-B155-5E94B43D926A}` e tre componenti. Per ciascuno la proprietà PnP del dispositivo padre rimandava al codec e il codice PnP era 0.

| Componente | Riferimento nell’estensione | INF e versione |
|---|---|---|
| Effetti APO | `SWC\VEN_10EC&AID_0001` | `oem173.inf` → `realtekapo.inf` 13.0.6000.1905 |
| Servizio universale | `SWC\VEN_10EC&SID_0001` | `oem239.inf` → `realtekservice.inf` 1.0.1061.0 |
| Supporto all’app HSA | `SWC\VEN_10EC&HID_0001` | `oem240.inf` → `realtekhsa.inf` 11.0.6000.399 |

La verifica di sviluppo ha controllato separatamente i quattro INF e i relativi cataloghi. Il pulsante utente verifica la sola base. Le dichiarazioni dei componenti non dimostrano che Realtek Audio Control sia installata, il servizio attivo o gli effetti funzionanti. Binari accessori, microfono, jack, instradamento e ripristino non provati. [Architettura audio Microsoft](https://learn.microsoft.com/en-us/windows-hardware/drivers/audio/audio-universal-drivers#creating-a-componentized-audio-driver-installation).

### Wi-Fi

Il modello `AMD7922_DEFAULT.ndi` di MediaTek, Inc. indica il sottosistema 061614C3 senza revisione. L’INF del 29 giugno 2024 scrive 3.04.00.1063, equivalente al valore numerico 3.4.0.1063. La [voce Microsoft del 1º luglio 2026](https://www.catalog.update.microsoft.com/ScopedViewInline.aspx?updateid=0e5b57dd-323a-49c5-b119-12c353805eb9) riporta 3.6.0.1434 per quel sottosistema, x64, Windows 11 client 24H2 e successivi. Il confronto riguarda i metadati pubblici. Non abbiamo verificato il pacchetto successivo, l’idoneità della revisione specifica, la convalida MSI o l’offerta corrente di Windows Update. Nessuna attivazione, configurazione, prova di collegamento o uso del Wi-Fi come alternativa.

### Bluetooth e diagnostica

La radio osservata usa il driver incluso in Windows. `bth.inf` descrive VID 0A12 e PID 0001 senza revisione e usa il servizio BTHUSB. La versione 10.0.26100.10270 riguarda il componente Windows. Non identifica la versione radio, il firmware, la posizione interna o esterna o un modulo MediaTek. La specifica Bluetooth 5.3 della scheda madre resta separata. Nessun confronto con un presunto pacchetto Bluetooth RZ616. [Supporto radio in Windows](https://learn.microsoft.com/en-us/windows-hardware/drivers/bluetooth/bluetooth-host-radio-support).

`WppRecorder_UseTimeStamp` nell’INF Bluetooth documenta un riferimento alla [diagnostica WPP](https://learn.microsoft.com/en-us/windows-hardware/drivers/devtest/wpp-software-tracing). Anche le impostazioni di log del Wi-Fi vanno lette nel contesto del rispettivo INF. Questi riferimenti non provano l’invio di dati e non dimostrano l’assenza di telemetria. Nessuna traccia attivata, nessuna acquisizione di traffico e nessuna interrogazione delle periferiche abbinate per D15.

## Che cosa certifica il controllo

La verifica ripete la lettura dell’INF pubblicato e la risoluzione nello store prima e dopo il controllo. Richiede la directory prevista in FileRepository x64, file locali senza reindirizzamenti, dimensioni e SHA-256 esatti e verifica Windows dell’appartenenza di ogni INF e SYS al proprio catalogo. Per Realtek e MediaTek è richiesto Microsoft Windows Hardware Compatibility Publisher. Per Bluetooth il catalogo Microsoft Windows in CatRoot è separato dalla cartella del driver. La ricerca locale per hash di `bth.inf` e `BTHUSB.SYS` ha restituito lo stesso catalogo OneCore. La verifica usa la cache locale di Windows, senza un nuovo controllo online delle revoche.

Le copie riguardano sette INF, sette CAT e tre SYS. I confronti pubblici riguardano esclusivamente le due schede del Catalogo Microsoft citate. Nessun pacchetto sostitutivo acquisito. Nessuno staging, installazione, disinstallazione, recupero, firmware o riavvio. I profili radio sono riservati alla verifica nel catalogo UpdateCenter e HDAUDIO è già escluso dai tipi installabili. Una versione, una build o una firma diversa richiede nuove evidenze.

## Riproduzione delle prove isolate

Nella copia D15 con SDK .NET 10.0.405 e dipendenze ripristinate offline, usare la build ordinaria senza chiavi e un’area temporanea dedicata. Lanciare solo le modalità esplicite sotto. Non avviare SmokeTests senza argomenti.

```powershell
$env:TEMP = (Resolve-Path '..\temp\d15').Path
$env:TMP = $env:TEMP
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE = '1'
dotnet build UpdateCenter.sln -c Release --no-restore
$smoke = '.\Tests\UpdateCenter.SmokeTests\bin\Release\net10.0-windows10.0.17763.0\win-x64\UpdateCenter.SmokeTests.exe'
$inventario = (Resolve-Path '..\temp\d15\inventory-qa.json').Path
$fileLocali = (Resolve-Path '..\temp\d15\verified-input').Path
& $smoke --board-profile
& $smoke --board-bluetooth $fileLocali
& $smoke --board-files $fileLocali
& $smoke --board-ui
& $smoke --board-replay $inventario $fileLocali
& $smoke --driver-guides
& $smoke --driver-policy
& $smoke --initial-selection
```

Le copie di ingresso rimangono in locale, escluse dalle patch. I file pubblicati sono alla radice, ogni pacchetto ha una cartella con il nome dell’INF senza estensione e il catalogo Windows è in `bt-cat`. La riproduzione usa il lettore delle righe di inventario, `MainViewModel.ScanAsync`, il pannello WPF reale e il clic di verifica sulle copie. Le fonti della scansione e la risoluzione dei percorsi sono simulate. L’apertura del browser è intercettata nel test. I render sono del pannello isolato, in italiano chiaro a 480 pixel e inglese scuro a 1080 pixel, con testo grande. Nessuna interazione con la finestra installata.
