# D12 · NVIDIA GeForce RTX 4070 Ti

**GO per la verifica in sola lettura nella copia di sviluppo 2.1.2. NO-GO per l’installazione diretta o il recupero della GPU.** La versione pubblicata resta invariata.

## Cosa vede l’utente

Nella pagina **Driver e chipset**, dopo una scansione locale, il pannello compare soltanto se coincide l’intero profilo. Le guide già disponibili, l’eventuale NVIDIA App e il canale Windows Update rimangono indipendenti. La pagina non richiede l’attivazione della prova di rete. Una nuova acquisizione dell’inventario invalida le risposte precedenti. Il codice PnP 14 lascia visibile l’avviso di riavvio e blocca il confronto.

- **Confronta Game Ready online** chiede a NVIDIA le versioni per il modello desktop e Windows 11. Il confronto parte con un clic. La richiesta è fissa, senza identificatore dell’istanza, sottosistema, nome PC, versione installata, file o cookie dell’app. Come per ogni connessione HTTPS il server vede l’indirizzo IP di uscita.
- **Componenti e limiti** chiarisce il rapporto tra display, HD Audio, PhysX, NVIDIA App, telemetria, OEM, verifica grafica e recupero. Nessuna opzione viene modificata. Un riferimento alla telemetria nei file non documenta traffico effettivo o consenso.

## Profilo verificato il 24 dicembre 2026

| Controllo | Evidenza e criterio |
| --- | --- |
| Sistema | Windows 11 workstation x64, build 26320. La condizione è esatta. La scheda prodotto NVIDIA indica Windows 11, senza certificare questa specifica build. |
| Scheda | Una sola NVIDIA GeForce RTX 4070 Ti desktop della classe Display, `PCI\VEN_10DE&DEV_2782&SUBSYS_16E110DE&REV_A1` presente tra gli ID hardware e coerente con l’istanza. Un ID compatibile non basta. Escluse revisioni diverse, SUPER, notebook, dati discordanti e ambiguità. |
| Associazione osservata | Stessa istanza PnP e driver firmato secondo Windows, provider NVIDIA, `32.0.16.2147`, INF pubblicato `oem238.inf`, PnP 0. Il nome pubblicato varia tra PC. Si richiede un nome OEM valido e la medesima impronta, senza fissare il numero 238. La copia di test sostituisce il suffisso di istanza con `QA`. |
| Applicabilità dichiarata | Nel pacchetto della cache sono presenti 46 INF, di cui 43 Display, uno MEDIA, uno SoftwareDevice e uno USB. In `nv_dispi.inf`, il ramo NTamd64 da 26200 indica Section059 per il solo `PCI\VEN_10DE&DEV_2782`. Il ramo da 17134 indica Section058. Nessuna dichiarazione letterale con il sottosistema esatto e nessuna classe Extension nei 46 INF. Nessuna conclusione sulle personalizzazioni installate o distribuite separatamente. |
| File aggiuntivi | Section059 include `CopyINF=nvppc.inf`, una direttiva per file di telemetria e una voce DCH. L’INF PPC di classe USB elenca altri dispositivi. `setup.cfg` indica il componente critico Display.Driver e l’opzione enableTelemetry. Non è stato convalidato l’intero insieme dei componenti o il loro stato locale. |
| Ramo | Il 1° dicembre 2026 NVIDIA ha pubblicato 621.47 sia come [Game Ready](https://www.nvidia.com/download/driverResults.aspx/288950/en-us/1000/) sia come [Studio](https://www.nvidia.com/download/driverResults.aspx/288953/en-us/1000/). Il numero e la corrispondenza dell’INF non identificano la scelta locale del ramo. |
| Risultato | Il massimo tra i sei record Game Ready acquisiti è 621.47, uguale al riferimento locale. Un numero superiore produrrebbe solo un’indicazione di verifica manuale. Un numero inferiore non offre un downgrade. |

Il confronto utilizza il servizio della [pagina driver NVIDIA](https://www.nvidia.com/en-us/geforce/drivers/). La [richiesta fissa per il desktop](https://gfwsl.geforce.com/services_toolkit/services/com/nvidia/services/AjaxDriverService.php?func=DriverManualLookup&psid=127&pfid=1001&osID=135&languageCode=1033&beta=0&isWHQL=1&dltype=-1&sort1=0&numberOfResults=6&dch=1) seleziona la serie 127, il prodotto 1001 e Windows 11. I metadati pubblici via HTTPS non sono un catalogo firmato di UpdateCenter. Tempo massimo richiesto di 15 secondi e limite di 256 KiB. Redirect, risposte ambigue, miste, non WHQL, beta, Studio o estranee al modello esatto non forniscono un risultato. L’app non segue gli URL ricevuti. L’API del sito può cambiare senza preavviso.

## Provenienza e integrità

La copia già presente nella cache Game Ready locale si chiama `621.47-desktop-win10-win11-64bit-international-dch-whql-g.exe`, di 841124536 byte. La pagina pubblica Game Ready indica 987,63 MB per la distribuzione generale. Non è stata scaricata quella variante e non le viene attribuita l’impronta del file di cache. Nessuna accettazione di licenza per conto dell’utente.

| Oggetto | SHA-256 |
| --- | --- |
| EXE di NVIDIA App, Authenticode NVIDIA Corporation | `EB7647000F2A3AA71A943BDA26D1DCB5A62C6DD6DBEBDD8ABB9242F346CF3681` |
| INF attivo e nv_dispi.inf nel pacchetto | `47E7C20A00D20671B9F277BCF1B78466982FD2FE3E7EAF2DF3AB3504311924C0` |
| NV_DISP.CAT | `25D382905C00218707087ACE88A3DFAA4B486F76674B1153F19C00E56392F820` |
| nvlddmkm.sys nel pacchetto | `65D6A3F5D8AF3955A3E7026FE650343C9C3101B94C14224164A9D27AF6E03774` |
| setup.cfg | `0B1E3981963CA7D1EBA1CA0E0BD2EAD667FA3DC5E70710872350D4306150DB7F` |
| Risposta acquisita del servizio NVIDIA | `C28364DCC471747F926A02EE9A722F748B960465A72210E425166830E49D53F6` |

L’harness verifica che l’INF e il SYS estratti appartengano a NV_DISP.CAT con firma Microsoft Windows Hardware Compatibility Publisher. La revoca è controllata con i dati in cache. Il confronto dell’INF pubblicato non misura il SYS caricato. In D23 il controllo dell’EXE e l’analisi statica dei membri estratti appartengono alle prove locali di sviluppo.

## Stati separati

| Passaggio | Stato |
| --- | --- |
| Lettura dei metadati pubblici | PASS in acquisizione separata. Il trasporto HTTP del pannello è stato simulato con quella risposta. |
| Download del pacchetto | Nessuno. Usata una copia locale esistente. |
| Preparazione | PASS per l’analisi statica e la verifica dei file indicati. Nessun caricamento nel Driver Store. |
| Associazione | Osservato il driver iniziale già associato. Nessuna nuova associazione tentata. |
| Grafica, riavvio e recupero | NOT TESTED. PnP 0 all’acquisizione. Nessuna prova del rendering della GPU o dell’assenza di riavvii pendenti a livello di sistema. Nessun ripristino simulato o reale della GPU. |

Il catalogo installabile rifiuta l’ID della famiglia 2782 anche senza revisione. Il pannello non crea proposte, selezioni, piani elevati o comandi LAN. I percorsi sperimentali Intel e Realtek restano disattivati nella build ordinaria. Un backup INF di rete non copre il driver video, gli altri dispositivi del pacchetto, il pannello DCH, le impostazioni del display o la disponibilità dello schermo dopo il cambio del driver.

## Riproduzione isolata

Usare la build Release ordinaria, senza chiave di produzione o variante sperimentale, con TEMP e TMP in un’area di prova e SDK .NET 10.0.405. Dopo un ripristino offline con le dipendenze disponibili, compilare la soluzione con `dotnet build UpdateCenter.sln -c Release --no-restore`. Eseguire esclusivamente le modalità esplicite sotto. Non avviare il programma SmokeTests senza argomenti.

```powershell
$smoke = '.\Tests\UpdateCenter.SmokeTests\bin\Release\net10.0-windows10.0.17763.0\win-x64\UpdateCenter.SmokeTests.exe'
& $smoke --nvidia-profile
& $smoke --nvidia-ui
& $smoke --nvidia-source $json
& $smoke --nvidia-files $exe $estratti
& $smoke --nvidia-replay $inventario $json $exe
& $smoke --driver-guides
& $smoke --driver-policy
& $smoke --initial-selection
& $smoke --realtek-unconfigured
```

Gli argomenti sono percorsi locali assoluti. Usare l’EXE già acquisito legittimamente e i dati di prova conservati nell’area isolata. La cartella degli estratti deve contenere `setup.cfg`, `Display.Driver\NV_DISP.CAT`, `Display.Driver\nv_dispi.inf` e `Display.Driver\nvlddmkm.sys`. Gli estratti sono stati letti con 7-Zip, senza eseguire il pacchetto. Il test di alterazione crea una copia temporanea aggiuntiva di circa 841 MB. Il JSON è la risposta registrata, non un download al momento del test. L’inventario è la riga Windows anonimizzata con build e digest acquisiti separatamente. Il test usa l’architettura x64 e il tipo workstation come dati noti.

La prova WPF esegue ScanAsync del modello di vista con fonti isolate, i controlli reali, i due eventi Click, la risposta registrata e il file reale. Il selettore nativo e la connessione HTTP sono sostituiti nel test. Nessuna finestra dell’utente viene comandata. Prima di considerare un’installazione NVIDIA servono una strategia specifica per aggiornamento e recupero del display, i vincoli OEM e dei componenti, e un’autorizzazione separata per eventuali prove fisiche. Il prossimo ambito di sviluppo previsto è AMD, con profili distinti per grafica e chipset.
