# D13 · AMD Radeon integrata

**GO per il riconoscimento, il confronto informativo datato e la verifica dei file del driver esistente. NO-GO per l’installazione e il recupero del display.** Copia di sviluppo 2.1.2 derivata da D12. Nessuna variazione della versione pubblicata.

## Uso in Driver e chipset

Dopo la scansione locale, il pannello Radeon compare solo per il profilo esatto. La scansione legge l’identità e l’impronta dell’INF associato. Non effettua richieste AMD o MSI. Il pulsante **Verifica file del driver** controlla in lettura l’INF pubblicato e i tre file del pacchetto grafico indicati sotto. I pulsanti **Apri sito AMD** e **Apri supporto MSI** aprono nel browser le due pagine di supporto fisse solo su richiesta. Nessun collegamento ricevuto dai pacchetti o dall’inventario viene eseguito.

Un nuovo inventario annulla le operazioni precedenti e scarta gli esiti tardivi. Il codice PnP 14 mostra l’avviso di riavvio e blocca le azioni. Gli altri errori o i dati mancanti escludono il profilo. Le guide generiche e Windows Update conservano le proprie regole. Il catalogo di installazione diretta respinge la famiglia PCI 1002/164E anche se un documento tentasse di presentarla come pacchetto di rete.

## Identità verificata

| Condizione | Evidenza del 24 dicembre 2026 |
| --- | --- |
| Sistema | Windows 11 workstation x64, build 26320. Il profilo esige la build osservata. |
| Processore | AuthenticAMD, AMD Ryzen 7 7800X3D 8-Core Processor. La [scheda tecnica AMD](https://www.amd.com/en/products/processors/desktops/ryzen/7000-series/amd-ryzen-7-7800x3d.html) documenta la Radeon integrata. |
| Computer e baseboard | Micro-Star International Co., Ltd., MS-7E16. Una sola X670E GAMING PLUS WIFI (MS-7E16) versione 1.0. MSI descrive le uscite video utilizzabili con processori dotati di grafica integrata. [Specifiche MSI](https://www.msi.com/Motherboard/X670E-GAMING-PLUS-WIFI/Specification) |
| Controller | Classe Display, AMD Radeon(TM) Graphics, `PCI\VEN_1002&DEV_164E&SUBSYS_7E161462&REV_CB`. Necessari l’ID completo tra gli ID hardware e l’istanza coerente. Gli ID compatibili da soli non autorizzano il profilo. |
| Coesistenza | La GeForce separata può coesistere. Una seconda Radeon ambigua, un’altra variante, una riga di chipset o la sola presenza del processore non qualificano il dispositivo. |
| Associazione iniziale | Corrispondenza tra istanza PnP e record del driver, PnP 0, provider Advanced Micro Devices, Inc., firmato secondo Windows, Windows INF 32.0.21037.1004 del 28/11/2025. Nome pubblicato osservato `oem16.inf`. Il programma accetta un altro numero OEM solo se l’impronta e tutti gli altri requisiti coincidono. |

Il codice acquisisce produttore, prodotto e revisione della baseboard solo per il modello MS-7E16. Nessun numero di serie. La mancanza di questi campi lascia disponibile l’inventario ordinario. La copia di prova usa il suffisso di istanza fittizio `QA`.

## Confronto delle versioni

La [pagina AMD dedicata al 7800X3D](https://www.amd.com/en/support/downloads/drivers.html/processors/ryzen/ryzen-7000-series/amd-ryzen-7-7800x3d.html) riporta **Adrenalin 26.12.1 WHQL Recommended** del 16 dicembre 2026. Si tratta di un riferimento incorporato e datato. Il pannello non sostiene che sia sempre l’ultima versione e non interroga il sito in background.

| Campo | Valore | Significato |
| --- | --- | --- |
| Windows DriverVer della scheda | 32.0.21037.1004 | Driver associato nell’inventario |
| Etichetta interna nell’intestazione INF | 25.10.37.01 | Dato di compilazione. Versione commerciale installata non accertata |
| Primo driver grafico nelle note AMD 26.12.1 | 26.20.31.05 → 32.0.32031.5009 | Riferimento Windows più alto |
| Secondo driver grafico nelle stesse note | 25.10.45.35 → 32.0.21045.35002 | Riferimento Windows più alto |

Le [note ufficiali AMD](https://www.amd.com/en/resources/support-articles/release-notes/RN-RAD-WIN-26-12-1.html) distinguono due rami grafici e un componente NPU. Non assegnano in modo univoco uno dei due driver grafici a questa istanza e a questa revisione. Il confronto numerico non dimostra l’applicabilità di un aggiornamento. Il [supporto MSI](https://www.msi.com/Motherboard/X670E-GAMING-PLUS-WIFI/support) espone un catalogo dinamico. La richiesta diretta dei metadati ha restituito HTTP 403. Non sono stati verificati un pacchetto OEM grafico successivo e la relativa impronta. Non è stato scaricato il pacchetto AMD 26.12.1 e non si è accettata alcuna licenza.

## Prove sul pacchetto esistente

La funzione [SetupGetInfDriverStoreLocationW](https://learn.microsoft.com/en-us/windows/win32/api/setupapi/nf-setupapi-setupgetinfdriverstorelocationw) risolve l’INF pubblicato nel Driver Store. La risoluzione di `oem16.inf` è stata osservata in sola lettura separatamente dai test. Il controllo nel pannello verifica nuovamente mappatura e impronta al termine. Accetta solo una sottocartella diretta di FileRepository con nome previsto e file su disco locale. I file e le cartelle sono mantenuti aperti durante il controllo delle impronte e del catalogo. Non si aggiungono pacchetti allo store.

| File | Dimensione | SHA-256 |
| --- | ---: | --- |
| oem16.inf e u0196283.inf | 654831 | `44A88145466B9C58F7EDC6A5897111C9EA756BF6A07EF262AC1CE55B1F86451D` |
| u0196283.cat | 3217448 | `BEFA40E3B604FA511CD8F93668A2DFAA0010E823DBEA63FF3981CAD9A5F47938` |
| B025522/amdkmdag.sys | 101990416 | `6BCC7FD650016FB3D0FB36ECF422BD634695DFA790A2279D1DE26D646868E165` |

La verifica di appartenenza dell’INF e del SYS al CAT esplicito ha restituito Microsoft Windows Hardware Compatibility Publisher. La revoca è controllata usando i dati in cache. Il pacchetto proviene dal Driver Store locale e l’INF indica AMD come provider. Il canale di distribuzione iniziale non è dimostrato.

Nel ramo di classe Display `ATI.Mfg.NTamd64.10.0.1..16299`, la voce `AMD164E.323` associa il sottosistema esatto e REV_CB a `ati2mtag_Raphael`. Il servizio video rimanda al SYS verificato. L’INF dichiara anche AMDFDANS, AMDOCL e AMDWIN. Questi componenti software separati non sono certificati dal controllo dei tre file. Non viene verificata l’intera suite Adrenalin.

## Confini e criteri di uscita

- **PASS** per il pacchetto grafico iniziale, la corrispondenza documentale del profilo e il comportamento dell’interfaccia in prova isolata.
- **NO-GO** per un’offerta diretta. Mancano il pacchetto successivo identificato per ramo e variante, la sua verifica OEM e una strategia provata di recupero della grafica. Il backup dei driver di rete non risolve il recupero del display.
- **Non eseguiti** download del successore, preparazione di un’installazione, staging, nuova associazione, esecuzione dell’installer, riavvio o ripristino. Nessuna prova del SYS attualmente in esecuzione, del rendering sulla GPU, di assenza di riavvii pendenti a livello di sistema o di funzionamento dopo aggiornamento.
- **Opzioni distinte**. AMD documenta modalità di installazione Default, Minimal e Driver Only. Factory Reset può compromettere il ritorno alla versione precedente. Nessuna opzione è stata invocata. [Opzioni AMD](https://www.amd.com/en/resources/support-articles/faqs/RSX2-Install.html)
- **Telemetria**. Il programma di esperienza utente AMD prevede consenso revocabile. Lo stato locale non è stato letto o modificato. [Informativa AMD](https://www.amd.com/en/legal/privacy/user-experience-program.html)
- **Chipset**. Non si usa Auto-Detect. Il chipset resta nel perimetro D14. Il profilo D12 NVIDIA conserva il suo limite informativo e le prove sperimentali di rete restano disattivate nella build ordinaria.

## Riproduzione

Usare la copia di collaudo, SDK .NET 10.0.405, ripristino offline, TEMP e TMP isolati e build Release ordinaria senza chiavi di prova. Compilare con `dotnet build UpdateCenter.sln -c Release --no-restore`. Eseguire esclusivamente le modalità esplicite sotto. Non eseguire SmokeTests senza argomenti.

```powershell
$smoke = '.\Tests\UpdateCenter.SmokeTests\bin\Release\net10.0-windows10.0.17763.0\win-x64\UpdateCenter.SmokeTests.exe'
$inventario = (Resolve-Path '..\temp\d13\inventory-qa.json').Path
$fileLocali = (Resolve-Path '..\temp\d13\verified-input').Path
& $smoke --radeon-profile
& $smoke --radeon-binding
& $smoke --radeon-ui
& $smoke --radeon-files $fileLocali
& $smoke --radeon-replay $inventario $fileLocali
& $smoke --driver-guides
& $smoke --driver-policy
& $smoke --initial-selection
```

I dati locali non sono distribuiti con le patch. La cartella di input contiene i quattro file con la struttura della tabella precedente. Il test negativo usa una copia temporanea dei file. Il test di interfaccia esegue ScanAsync del modello di vista con fonti simulate, il pannello WPF di produzione, il clic e la verifica dei file reali in copia. Simula la risoluzione dei percorsi dello store. Intercetta i collegamenti al browser e non invia comandi alla sessione dell’utente. Il test separato di inventario usa la stringa PowerShell controllata tramite impronta, sostituendo tutte le interrogazioni CIM con dati sintetici.
