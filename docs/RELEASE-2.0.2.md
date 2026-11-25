## Italiano

**Update Center 2.0.2**

- Più aggiornamenti sono selezionabili con le patch stabili compatibili dei rami WinGet 1.29 e 1.30. L’app verifica sul PC i comandi necessari per ciascuna operazione. La compatibilità è stata osservata anche con WinGet v1.29.380.
- Per i major upgrade MSI, l’app può leggere le regole di sostituzione dal pacchetto ufficiale verificato e confrontarle con la registrazione Windows Installer. Un cambio di ProductCode è ammesso quando le regole identificano la copia da sostituire. OneWare Studio 1.0.23.0 → 1.0.48 è un caso verificato in simulazione e richiede una conferma individuale.
- **Scegli copia** permette di selezionare un’installazione quando WinGet e l’installer possono indirizzarla in modo univoco. Per 7-Zip installato con EXE, l’app può mantenere tecnologia, architettura e directory anche quando il catalogo offre un MSI alternativo.
- La scansione può utilizzare i manifest della sorgente ufficiale WinGet quando GitHub limita le richieste. Sono stati recuperati anche aggiornamenti Portable e MSIX per i quali l’app può verificare identità e destinazione.

- L’aggiornamento interno dalla 2.0.0 corretta controlla i digest pubblici di GitHub, il manifesto della 2.0.2 e il checksum del pacchetto selezionato. La migrazione diretta dalla 1.1.5 verifica anche la provenienza della copia precedente. Setup aggiorna l’installazione nello stesso profilo Windows. Il Portable conserva la copia precedente fino alla conferma del nuovo avvio.

Nella scansione fisica della build di fase 4 sul desktop, l’app ha ammesso 28 dei 43 aggiornamenti rilevati. La copertura dipende dalle copie installate e dai pacchetti offerti. La 2.0.1 ritirata resta esclusa.

## English

**Update Center 2.0.2**

- More updates are selectable on compatible stable patches of WinGet 1.29 and 1.30. The app checks which commands the installed client supports for each operation. Compatible updates were also observed with WinGet v1.29.380.
- For MSI major upgrades, the app can read replacement rules from the verified official package and compare them with the Windows Installer registration. A ProductCode change is allowed when those rules identify the copy to replace. The OneWare Studio 1.0.23.0 → 1.0.48 update passed simulated execution and requires individual confirmation.
- **Choose copy** lets you select an installation when WinGet and the installer can uniquely target it. For an EXE installation of 7-Zip, the app can retain the installer type, architecture and directory even when the catalog also offers an MSI.
- The scan can use manifests from the official WinGet source when GitHub rate-limits requests. More Portable and MSIX updates are selectable when the app can verify the package identity and destination.

- In-app updates from the corrected 2.0.0 check the public GitHub digests, the 2.0.2 manifest and the checksum of the selected package. Direct migration from 1.1.5 also verifies the previous copy’s origin. Setup updates the installation under the same Windows profile. The Portable retains the previous copy until the new window confirms startup.

A physical desktop scan with the phase 4 build admitted 28 of 43 detected updates. Coverage depends on the installed copies and the available packages. Withdrawn version 2.0.1 remains excluded.
