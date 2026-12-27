## Italiano

### Novità della 2.1.3

- **Scansione.** La ricerca dei driver può iniziare appena è pronto l’inventario dei dispositivi, mentre prosegue il controllo dei programmi. In **Driver e chipset**, **Controlla driver** conserva le scelte sui programmi.
- **Risultati parziali.** In **Dettagli scansione** vedi quali controlli sono riusciti. Se una fonte non ha risposto, usa **Riprova controlli falliti**. La data dell’ultimo tentativo è distinta da quella dell’ultima scansione completa.
- **Selezione.** **Seleziona standard** riguarda solo gli aggiornamenti ordinari visibili. Se un programma può essere rimosso prima dell’installazione della nuova versione, leggi l’avviso e spuntalo singolarmente. **Rivedi selezione** mostra il riepilogo prima della conferma.
- **Cosa è cambiato.** Confronta i risultati delle ultime due scansioni complete. Scegli **Rimanda** per nascondere una versione idonea per sette giorni. La ritrovi in **Rimandati**. Se nel frattempo esce una versione successiva, la vedrai alla prossima scansione.
- **Aggiornamenti di Windows.** In **Strumenti › Hardware** puoi avviare un controllo separato degli aggiornamenti ordinari del sistema. Per installarli, scegli **Apri Windows Update**. Questi aggiornamenti restano fuori dalla coda di Update Center.

### Come aggiornare

Dalla **2.1.2**, **2.1.1**, **2.1.0 corretta**, **2.0.2** e **2.0.0 corretta**, apri **Impostazioni → Aggiornamenti di Update Center → Controlla ora**. L’app cerca direttamente il pacchetto del formato che usi, Setup o Portable. Per le versioni 2.1.0 e 2.0.0 conta l’eseguibile della distribuzione corretta, anche se la prima edizione mostra lo stesso numero di versione.

Per le prime edizioni sostituite, la 2.0.1 ritirata, le versioni 1.x o una copia che l’app non riconosce, usa l’aggiornamento manuale. Scarica lo stesso formato dalla [pagina ufficiale delle release](https://github.com/Illidan0S/UpdateCenter/releases). Con Setup mantieni lo stesso account Windows e la stessa cartella. Con Portable chiudi l’app e conserva una copia del file precedente prima di sostituirlo.

Come nella 2.1.2, gli eseguibili sono privi di firma Authenticode. Verifica lo SHA-256 nel file .sha256 corrispondente. Il manifesto UpdateCenter-v2.1.3-update.json riporta entrambe le impronte. Questi controlli dipendono dal repository ufficiale e non certificano l’identità dell’editore.

---

## English

### What’s new in 2.1.3

- **Scan results.** Driver checks can start as soon as the device inventory is ready, while the app scan continues. In **Drivers and chipset**, **Check drivers** preserves your software selections.
- **Partial results.** Open **Scan details** to see which checks succeeded. If a source did not respond, choose **Retry failed checks**. The app shows the last attempt and the last full scan separately.
- **Selection.** **Select standard** applies only to routine updates currently in view. If an installer may remove the current version first, review the warning and select that update individually. **Review selection** shows the summary before you confirm installation.
- **What changed.** Compare results from the last two complete scans. Choose **Defer** to hide an eligible version for seven days. You can find it under **Deferred**. If a newer version becomes available, it will appear on your next scan.
- **Windows updates.** In **Tools › Hardware**, you can separately check for regular Windows updates. Choose **Open Windows Update** to install them. These updates stay out of the Update Center queue.

### How to update

From **2.1.2**, **2.1.1**, **corrected 2.1.0**, **2.0.2** or **corrected 2.0.0**, open **Settings → Update Center updates → Check now**. The app looks for the matching Setup or Portable package directly. For 2.1.0 and 2.0.0, the executable must come from the corrected release even though the original edition shows the same version number.

For the superseded editions, withdrawn 2.0.1, versions 1.x or an unrecognized copy, update manually. Download the same package type from the [official releases page](https://github.com/Illidan0S/UpdateCenter/releases). For Setup, use the same Windows account and folder. For Portable, close the app and back up your previous file before replacing it.

As in 2.1.2, the executables have no Authenticode signature. Check the SHA-256 against the matching .sha256 file. The UpdateCenter-v2.1.3-update.json manifest lists both hashes. These checks rely on the official repository and do not certify publisher identity.
