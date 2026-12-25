# D14 · Chipset AMD X670E/X670

**GO per il riconoscimento del profilo osservato, il confronto datato e la verifica locale. NO-GO per l’installazione del pacchetto e dei singoli componenti.** Copia di sviluppo 2.1.2 da D13. Versione pubblicata invariata.

## Nella pagina Driver e chipset

La scheda **Chipset AMD · Solo confronto** mostra il numero di componenti identificati, i dispositivi distinti e quante versioni nelle note AMD sono superiori alle versioni Windows osservate. La sezione **Versioni e verifica locale** parte chiusa e usa lo scorrimento della pagina. Un nuovo inventario invalida i risultati precedenti. Gli esiti vengono mostrati separatamente per componente.

- **Verifica file locali** legge i pacchetti già presenti. Confronta gli INF pubblicati, le impronte dei file del Driver Store e la loro appartenenza ai cataloghi Microsoft. Il controllo è su richiesta. Nessuna installazione o richiesta di elevazione.
- **Apri note AMD** apre solo la pagina ufficiale fissa del pacchetto di riferimento nel browser. La scansione del chipset non contatta AMD o MSI. Il profilo non crea aggiornamenti selezionabili, piani di installazione o comandi di rete.

## Identificazione del sistema

Osservato il 24 dicembre 2026 su Windows 11 workstation x64 build 26320. Modello di computer MSI MS-7E16, scheda madre X670E GAMING PLUS WIFI (MS-7E16) versione 1.0, AMD Ryzen 7 7800X3D 8-Core Processor. La [scheda MSI](https://www.msi.com/Motherboard/X670E-GAMING-PLUS-WIFI/Specification) usa X670E nel nome del prodotto e X670 per il chipset. La [pagina AMD della famiglia](https://www.amd.com/en/support/downloads/drivers.html/chipsets/am5/x670e.html) raggruppa X670E/X670 e include i processori desktop Ryzen 7000. Non si presume che qualunque dispositivo sulla stessa scheda sia applicabile.

Oltre a questi controlli il pannello richiede almeno una delle due corrispondenze PCI osservate, SMBus o PSP, con identificatore, sottosistema, revisione, provider, versione, classe, istanza e impronta dell’INF esatti. Gli identificativi ACPI da soli non identificano la scheda madre. Le corrispondenze ambigue o incomplete vengono escluse componente per componente. Per PT GPIO si richiedono due istanze distinte dello stesso profilo con lo stesso INF pubblicato. Il conteggio precede il raggruppamento grafico delle righe. Un codice PnP 14 su una corrispondenza riconosciuta blocca i pulsanti fino a una nuova scansione. Gli altri stati anomali non qualificano il componente.

## Pacchetto e singoli driver

La voce locale AMD Chipset Software nella disinstallazione a 32 bit riporta **8.05.04.516**. È una lettura puntuale di nome, editore e versione della chiave AMD_Chipset_IODrivers. Se il valore manca o risulta incoerente il pannello non lo deduce dai driver. Il pacchetto di confronto pubblicato da AMD il **3 dicembre 2026** è **8.11.26.148**. Il dato è incorporato e datato, senza pretesa di aggiornamento automatico. I due numeri identificano pacchetti commerciali. Tutti i confronti sottostanti usano le versioni Windows 11 dei singoli componenti nelle [note ufficiali AMD](https://www.amd.com/en/resources/support-articles/release-notes/RN-RYZEN-CHIPSET-8-11-26-148.html).

| Componente e classe | Identità osservata | Driver locale | Rif. AMD | Esito |
| --- | --- | --- | --- | --- |
| PSP 11.0 · SecurityDevices | PCI 1022:1649, SUBSYS 7E161462, REV 00 | 5.44.0.0 | 5.53.0.0 | Riferimento superiore |
| PPM Provisioning File · System | ACPI AMDI0052 | 8.0.0.62 | 8.0.0.66 | Riferimento superiore |
| SMBus · System | PCI 1022:790B, SUBSYS 7E161462, REV 71 | 5.12.0.44 | 5.12.0.44 | Uguale |
| GPIO2 · System | ACPI AMDI0030 | 2.2.0.137 | 2.2.0.137 | Uguale |
| PT GPIO · System, due istanze | ACPI AMDIF031 | 3.0.5.0 | 3.0.5.0 | Uguale |
| 3D V-Cache Performance Optimizer · System | ACPI AMDI0101 | 1.0.0.12 | 1.0.0.12 | Uguale |

Gli INF SMBus e PSP elencano gli ID generici PCI del produttore e del dispositivo. Il controllo di sottosistema e revisione viene dall’inventario. I nomi uguali dei due tipi di GPIO non stabiliscono equivalenza. Per PT GPIO le note Windows 10 riportano 3.0.3.0, esclusa dal confronto Windows 11.

**PCI Device** 1.0.0.90 e **AMD Interface** 2.0.0.29 sono due voci distinte delle note AMD. Nella cache locale si trovano INF per PCI Device e AMD Interface, senza un’associazione verificata a queste istanze. Non sono aggiunti alla tabella come driver installati. La presenza di SMBus non dimostra l’installazione di Interface. **PPM Provisioning File** è separato da Ryzen Power Plan e Processor Power Management Support 8.0.1.13. Le note AMD riportano anche possibili mancate installazioni o aggiornamenti di Ryzen PPKG. Due numeri superiori non dimostrano che vi siano due installazioni applicabili.

## Evidenze e confini

| INF pubblicato osservato | INF del pacchetto | File controllati |
| --- | --- | --- |
| oem120.inf | amdpsp.inf | INF, CAT, SYS |
| oem209.inf | amdppkg.inf | INF, CAT, SYS |
| oem35.inf | smbusamd.inf | INF e CAT, servizio nullo |
| oem74.inf | amdgpio2.inf | INF, CAT, SYS |
| oem158.inf | amdgpio3.inf | INF, CAT, SYS |
| oem118.inf | amd3dvcache.inf | INF, CAT, SYS |

I numeri OEM sono quelli rilevati, non requisiti fissi. Le sei risoluzioni via SetupGetInfDriverStoreLocationW in lettura hanno restituito file identici agli INF pubblicati. Il controllo nel pannello verifica nuovamente il collegamento e l’impronta al termine. I 17 file del Driver Store sono stati copiati in un’area isolata. I sei INF e i cinque SYS sono stati convalidati rispetto ai rispettivi cataloghi con firma Microsoft Windows Hardware Compatibility Publisher. La revoca è controllata con dati in cache. Il pacchetto locale documenta il driver di partenza, senza provare il canale di distribuzione iniziale.

Il controllo esclude gli EXE dei servizi aggiuntivi, le DLL accessorie e il contenuto o lo stato dei singoli file di provisioning. Per PSP il SYS del pacchetto non dimostra il binario in esecuzione o lo stato del firmware. La presenza di un file di provisioning per NVMe non identifica un driver di storage. La verifica del driver Windows PSP è distinta dal firmware PSP. Non sono coinvolti BIOS, firmware, RAID, SATA, NVMe, rete, grafica, audio o Bluetooth.

Non è stata verificata la compatibilità individuale di un pacchetto successivo. Il [supporto MSI](https://www.msi.com/Motherboard/X670E-GAMING-PLUS-WIFI/support) non ha fornito un pacchetto OEM specifico verificabile per questa prova. Nessun download o avvio di installer. La procedura multiparte, il suo ordine di installazione, il recupero dei componenti e un eventuale riavvio sono fuori perimetro. I meccanismi di backup e ripristino dei driver di rete non coprono il chipset. I percorsi sperimentali precedenti rimangono invariati e disabilitati nella build ordinaria.

## Riproduzione delle prove isolate

Usare la copia D14 con SDK .NET 10.0.405, ripristino offline, TEMP e TMP isolati e build Release ordinaria senza chiavi di prova. Compilare con `dotnet build UpdateCenter.sln -c Release --no-restore`. Eseguire esclusivamente le modalità esplicite sotto. Non avviare SmokeTests senza argomenti.

```powershell
$smoke = '.\Tests\UpdateCenter.SmokeTests\bin\Release\net10.0-windows10.0.17763.0\win-x64\UpdateCenter.SmokeTests.exe'
$inventario = (Resolve-Path '..\temp\d14\inventory-qa.json').Path
$pacchetto = (Resolve-Path '..\temp\d14\bundle-qa.json').Path
$fileLocali = (Resolve-Path '..\temp\d14\verified-input').Path
& $smoke --chipset-profile
& $smoke --chipset-binding
& $smoke --chipset-ui
& $smoke --chipset-files $fileLocali
& $smoke --chipset-replay $inventario $pacchetto $fileLocali
& $smoke --driver-guides
& $smoke --driver-policy
& $smoke --initial-selection
```

Gli ingressi di prova sono locali, esclusi dalle patch. L’inventario sostituisce le istanze con suffissi QA distinti. La radice delle copie contiene i sei INF pubblicati e una cartella per pacchetto, con lo stesso nome dell’INF senza estensione. Il test di interfaccia usa ScanAsync del modello di vista con fonti simulate, i controlli reali, i file autentici in copia e gli eventi Click. La risoluzione dei percorsi dello store e la lettura del registro sono riprodotte con dati isolati. L’apertura del browser è intercettata. Nessun comando è inviato all’app installata.
