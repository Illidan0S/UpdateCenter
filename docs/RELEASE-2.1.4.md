## Italiano

### Compatibilità della 2.1.4

Update Center può gestire più aggiornamenti da WinGet. Prima di avviarli controlla di nuovo il pacchetto e la copia installata. Se la destinazione è incerta, l’aggiornamento resta manuale.

| Aggiornamenti rilevati sul PC di prova | 2.1.3 | 2.1.4 | Variazione |
| --- | ---: | ---: | ---: |
| Selezionabili subito | 13/27 | 22/27 | +69,2% (+33,3 punti percentuali) |
| Preselezionati | 12 | 18 | +50% |

Nella ripetizione isolata, dopo le verifiche facoltative di WSL e Python 3.10, gli aggiornamenti gestibili sono saliti a **24/27**. La prima prova si era fermata a 23 perché la verifica di Python 3.10 non era riuscita. Sono rimasti manuali Epic Games Launcher, Epic Online Services e Opera GX.

Abbiamo simulato l’avvio degli aggiornamenti sullo stesso PC. È cambiata solo l’offerta di Cursor. I risultati dipendono dal PC e dal catalogo e non misurano la velocità o il successo delle installazioni.

### Novità

- **Home** mostra quanti controlli sono riusciti e quali sono ancora in corso. In **Aggiornamenti**, gli avvisi comuni compaiono una volta per gruppo. Le conferme restano individuali.
- Se una sola copia è verificata e tutte le altre sono escluse, Update Center la sceglie automaticamente. Se più copie sono idonee, usa **Scegli copia** nella tabella principale. La scelta segue le normali regole di selezione e conferma.
- **Gestisci copie** protegge la destinazione e permette di verificare la rimozione delle altre installazioni indipendenti. Serve una conferma separata. La rimozione può incidere sui dati condivisi e non prevede ripristino automatico. Le voci che condividono lo stesso eseguibile restano protette.
- **Ricontrolla** ripete la verifica di una singola offerta WinGet bloccata e conserva le altre selezioni.
- **Rivedi selezione** si adatta all’area utile del monitor. Un avviso segnala quando il portatile è scollegato e la batteria è sotto il 30%. Restano attivi i blocchi di sicurezza per gli aggiornamenti sensibili.

### Prima di confermare

Salva il lavoro e chiudi le app interessate. **Verifica MSI** può scaricare fino a 384 MiB. **Verifica pacchetti** controlla due file firmati fino a 32 MiB ciascuno. Questi controlli non avviano gli installer. Alcuni aggiornamenti rimuovono la versione precedente e, in caso di errore, possono richiedere una reinstallazione.

Gli installer Anysphere di Cursor 3.36.17 e 3.36.19 possono mostrare il nome «Grok Build». Update Center verifica che versione, manifesto, indirizzo e impronta corrispondano allo stesso pacchetto.

### Come aggiornare

Dalle versioni pubbliche **2.1.3, 2.1.2, 2.1.1, 2.1.0 corretta, 2.0.2 e 2.0.0 corretta**, scegli **Impostazioni → Aggiornamenti di Update Center → Controlla ora**. L’app cerca il formato in uso, Setup o Portable.

Per le prime edizioni sostituite, la 2.0.1 ritirata, le versioni 1.x o una copia non riconosciuta, scarica lo stesso formato dalle [release ufficiali](https://github.com/Illidan0S/UpdateCenter/releases). Con Setup mantieni account e cartella. Con Portable chiudi l’app e conserva una copia del file precedente.

**Portable** aggiorna anche il numero di versione nel nome del file ufficiale. Al primo aggiornamento, lascia riavviare l’app e poi chiudila del tutto per applicare il nuovo nome. L’app conserva i nomi personalizzati e non sovrascrive altre copie.

**Setup e Portable sono privi di firma Authenticode.** Confronta lo SHA-256 con quello pubblicato insieme al pacchetto. Il controllo dipende dall’integrità del repository e non certifica l’identità dell’editore.

---

## English

### Compatibility in 2.1.4

Update Center can manage more WinGet updates. It checks the package and installed copy again before starting. If the target is uncertain, the update stays manual.

| Updates detected on the test PC | 2.1.3 | 2.1.4 | Change |
| --- | ---: | ---: | ---: |
| Available for immediate selection | 13/27 | 22/27 | +69.2% (+33.3 percentage points) |
| Preselected | 12 | 18 | +50% |

In an isolated repeat run, **24/27** updates were eligible after optional checks for WSL and Python 3.10. The first run reached 23 because the Python 3.10 check failed. Epic Games Launcher, Epic Online Services and Opera GX still required manual updates.

We simulated starting the updates on the same PC. Only the Cursor offer changed. Results depend on the PC and catalog and do not measure speed or installation success.

### What’s new

- **Home** shows how many checks succeeded and which are still running. In **Updates**, shared warnings appear once per group. Individual confirmations still apply.
- When checks confirm one installation and rule out the others, Update Center chooses it automatically. If several qualify, use **Choose copy** in the main table. Normal selection and confirmation rules apply.
- **Manage copies** protects the update target and lets you check whether other independent installations can be removed. Uninstalling requires separate confirmation, may affect shared data and has no automatic rollback. Entries that share an executable remain protected.
- **Check again** rechecks one blocked WinGet offer and keeps your other selections.
- **Review selection** fits the current monitor’s work area. A warning appears when the laptop is unplugged and the battery is below 30%. Existing safety blocks for sensitive updates remain in force.

### Before confirming

Save your work and close the affected apps. **Check MSI** may download up to 384 MiB. **Check packages** inspects two signed files of up to 32 MiB each. These checks do not run the installers. Some updates remove the previous version and may require reinstallation if they fail.

The Anysphere installers for Cursor 3.36.17 and 3.36.19 may display the name “Grok Build”. Update Center checks that the version, manifest, URL and hash all match the same package.

### How to update

From public releases **2.1.3, 2.1.2, 2.1.1, corrected 2.1.0, 2.0.2 and corrected 2.0.0**, choose **Settings → Update Center updates → Check now**. The app looks for the format you already use, Setup or Portable.

For superseded builds, withdrawn version 2.0.1, 1.x releases or unrecognized copies, download the same format from the [official releases](https://github.com/Illidan0S/UpdateCenter/releases). Keep the same account and folder with Setup. With Portable, close the app and keep a copy of the previous executable.

**Portable** now updates the version number in the official filename. On the first update, let the app restart and then exit fully to finish renaming the file. Custom names are preserved and other copies are never overwritten.

**Setup and Portable have no Authenticode signature.** Check the SHA-256 against the digest published with the package. This check relies on the integrity of the repository and does not authenticate the publisher.
