## Italiano

- **Più aggiornamenti dall’app.** Migliora la compatibilità con WinGet. Se le verifiche confermano una sola copia aggiornabile, Update Center la sceglie. Da **Gestisci copie** puoi controllare le altre. La rimozione di una copia indipendente richiede una conferma separata.
- **Riepilogo più comodo.** **Rivedi selezione** si adatta allo schermo. Se il portatile è scollegato e la batteria è sotto il 30%, compare un avviso.
- **Scansione visibile in Home.** Vedi i controlli completati e quelli in corso. Con **Ricontrolla** puoi riprovare una singola offerta WinGet. L’aggiornamento del Portable può aggiornare anche il nome del file ufficiale.

### Compatibilità della 2.1.4 sul PC di prova

- Gli aggiornamenti selezionabili subito sono saliti da **13 a 22 su 27** (**+69,2%**, pari a **+33,3 punti percentuali**).
- Gli aggiornamenti preselezionati sono saliti da **12 a 18** (**+50%**).
- Dopo i controlli facoltativi per WSL e Python 3.10, la prova isolata è arrivata a **24 su 27**. La prima si era fermata a 23 perché la verifica di Python 3.10 non era riuscita.

Le prove hanno simulato l’avvio sullo stesso PC. È cambiata solo l’offerta di Cursor. Epic Games Launcher, Epic Online Services e Opera GX sono rimasti manuali.

### Come aggiornare

Dalla **2.1.3, 2.1.2, 2.1.1, 2.1.0 corretta, 2.0.2 o 2.0.0 corretta**, vai in **Impostazioni → Aggiornamenti di Update Center → Controlla ora**. L’app propone il formato in uso, Setup o Portable.

Dopo un aggiornamento tramite Setup, Update Center si riapre senza privilegi di amministratore. Se Windows impedisce il riavvio automatico, apri Update Center dal menu Start.

Se hai già installato la prima build della 2.1.4, scarica il pacchetto aggiornato e applicalo manualmente. Il numero di versione è lo stesso.

Per una versione ritirata o non riconosciuta scarica lo stesso formato dalle release ufficiali su GitHub. Con Setup mantieni account e cartella. Con Portable chiudi l’app e conserva una copia del file precedente.

Setup e Portable sono privi di firma Authenticode. Verifica lo **SHA-256** pubblicato con il pacchetto. Il controllo dipende dall’integrità del repository e non certifica l’identità dell’editore.

### Prima di aggiornare i programmi

Salva il lavoro e chiudi le app interessate. **Verifica MSI** può scaricare fino a 384 MiB. **Verifica pacchetti** controlla due file firmati fino a 32 MiB ciascuno. Alcuni aggiornamenti rimuovono la versione precedente e, in caso di errore, possono richiedere una reinstallazione. Gli installer Anysphere di Cursor 3.36.17 e 3.36.19 possono mostrare il nome «Grok Build».

---

## English

- **More updates in the app.** Improved WinGet compatibility. When checks confirm a single eligible installation, Update Center chooses it. Use **Manage copies** to review the others. Removing a separate copy requires its own confirmation.
- **A more compact review.** **Review selection** fits the screen. A warning appears when the laptop is unplugged and the battery is below 30%.
- **Scan progress on Home.** See which checks have finished and which are still running. **Check again** retries a single WinGet offer. Updating the Portable edition can also update its official filename.

### Compatibility in 2.1.4 on the test PC

- Immediately selectable updates rose from **13 to 22 of 27** (**+69.2%**, or **+33.3 percentage points**).
- Preselected updates rose from **12 to 18** (**+50%**).
- After optional WSL and Python 3.10 checks, the isolated run reached **24 of 27**. The first run reached 23 because the Python 3.10 check failed.

We simulated starting the updates on the same PC. Only the Cursor offer changed. Epic Games Launcher, Epic Online Services and Opera GX still required manual updates.

### How to update

From **2.1.3, 2.1.2, 2.1.1, corrected 2.1.0, 2.0.2 or corrected 2.0.0**, go to **Settings → Update Center updates → Check now**. The app offers the format you already use, Setup or Portable.

After a Setup update, Update Center reopens without administrator privileges. If Windows prevents it from reopening automatically, open Update Center from the Start menu.

If you already installed the first 2.1.4 build, download the updated package and apply it manually. The version number is the same.

For withdrawn or unrecognized versions, download the same format from the official GitHub releases. With Setup, keep the same account and folder. With Portable, close the app and back up the previous file.

Setup and Portable have no Authenticode signature. Check the **SHA-256** published with the package. This check relies on the integrity of the repository and does not authenticate the publisher.

### Before updating your programs

Save your work and close the affected apps. **Check MSI** may download up to 384 MiB. **Check packages** inspects two signed files of up to 32 MiB each. Some updates remove the previous version and may require reinstallation if they fail. The Anysphere installers for Cursor 3.36.17 and 3.36.19 may display the name “Grok Build”.
