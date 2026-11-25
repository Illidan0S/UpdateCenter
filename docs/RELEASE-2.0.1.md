## Italiano

**Update Center 2.0.1 · Release Candidate locale**

- Più aggiornamenti sono selezionabili con le patch stabili compatibili dei rami WinGet 1.29 e 1.30. L’app verifica sul PC i comandi necessari per ciascuna operazione. La compatibilità è stata osservata anche con WinGet v1.29.380.
- Per i major upgrade MSI, l’app può leggere le regole di sostituzione dal pacchetto ufficiale verificato e confrontarle con la registrazione Windows Installer. Un cambio di ProductCode è ammesso quando le regole identificano la copia da sostituire. OneWare Studio 1.0.23.0 → 1.0.48 è un caso verificato in simulazione e richiede una conferma individuale.
- **Scegli copia** permette di selezionare un’installazione quando WinGet e l’installer possono indirizzarla in modo univoco. Per 7-Zip installato con EXE, l’app può mantenere tecnologia, architettura e directory anche quando il catalogo offre un MSI alternativo.
- La scansione può utilizzare i manifest della sorgente ufficiale WinGet quando GitHub limita le richieste. Sono stati recuperati anche aggiornamenti Portable e MSIX per i quali l’app può verificare identità e destinazione.

Nella scansione fisica della build di fase 4 sul desktop, l’app ha ammesso 28 dei 43 aggiornamenti rilevati. La copertura dipende dalle copie installate e dai pacchetti offerti. Il numero 2.0.1 era già stato usato da una release ritirata ed è escluso dall’aggiornamento integrato della 2.0.0 pubblica. I pacchetti di questa RC sono destinati alle prove locali.

## English

**Update Center 2.0.1 · Local release candidate**

- More updates are selectable on compatible stable patches of WinGet 1.29 and 1.30. The app checks which commands the installed client supports for each operation. Compatible updates were also observed with WinGet v1.29.380.
- For MSI major upgrades, the app can read replacement rules from the verified official package and compare them with the Windows Installer registration. A ProductCode change is allowed when those rules identify the copy to replace. The OneWare Studio 1.0.23.0 → 1.0.48 update passed simulated execution and requires individual confirmation.
- **Choose copy** lets you select an installation when WinGet and the installer can uniquely target it. For an EXE installation of 7-Zip, the app can retain the installer type, architecture and directory even when the catalog also offers an MSI.
- The scan can use manifests from the official WinGet source when GitHub rate-limits requests. More Portable and MSIX updates are selectable when the app can verify the package identity and destination.

A physical desktop scan with the phase 4 build admitted 28 of 43 detected updates. Coverage depends on the installed copies and the available packages. Version 2.0.1 was previously withdrawn and the public 2.0.0 client excludes that version from in-app updates. These release candidate packages are for local testing.
