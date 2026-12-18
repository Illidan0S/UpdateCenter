## Italiano

### Novità rispetto alla 2.0.2

1. **Scansioni più rapide.** Update Center evita richieste duplicate a WinGet e gestisce meglio l’annullamento durante il controllo dei driver di Windows Update.
2. **Motivi dei blocchi più chiari.** Fai clic sulla colonna **Stato** per leggere e copiare il motivo di un blocco.
3. **Esiti più precisi.** La cronologia distingue gli aggiornamenti riusciti, falliti, bloccati o annullati da quelli in attesa di verifica o di riavvio.
4. **Più sicurezza quando hai più copie di un’app.** Update Center ricontrolla la sorgente, il pacchetto e la copia scelta. Se cambiano, la conferma precedente perde validità.
5. **Verifica dopo l’installazione.** Se la nuova versione appartiene a un’altra copia dell’app, l’aggiornamento resta da verificare.
6. **Conferma sul PC remoto.** Per gli aggiornamenti in rete locale, chi usa il PC gestito può controllare software e driver in un unico riepilogo. Se il collegamento si interrompe, gli aggiornamenti ancora in attesa di autorizzazione restano fermi.
7. **Dati più protetti.** Se un salvataggio si interrompe, Update Center recupera l’ultima copia valida disponibile di impostazioni e cronologia.
8. **Novità durante la scansione.** Dalla 2.1.0 puoi aprire **Vedi novità** senza interrompere la ricerca. Per installare l’aggiornamento, riapri le novità a scansione conclusa.

### Come aggiornare

Se usi la 2.0.2, attendi la fine di eventuali scansioni, poi apri **Impostazioni → Aggiornamenti di Update Center → Controlla ora** e conferma l’aggiornamento. Puoi passare direttamente alla 2.1.0 sia con Setup sia con Portable. Mantieni la stessa cartella, le impostazioni, la cronologia e le configurazioni di rete.

Se hai scaricato la prima edizione della 2.1.0, scarica di nuovo lo stesso formato da questa pagina. L’aggiornamento interno rileva solo versioni successive.

Per una nuova installazione scegli **Setup** oppure scarica **Portable** per avviare l’app senza installarla. Entrambi includono .NET 10. Gli eseguibili sono privi di firma digitale Authenticode. I file `.sha256` permettono di verificare i download.

### Prestazioni WinGet · benchmark offline

- Comandi WinGet per scansione **78 → 52 (−33,3%)**
- Richieste di dettagli **47 → 21 (−55,3%)**
- Tempo con archivio vuoto (standard) **20,32 ms → 13,84 ms (−31,9%)**
- Tempo senza archivio delle esclusioni **975,43 ms → 15,41 ms (−98,4%)**

Il test confronta il motore prima e dopo le ottimizzazioni M5 (da M4 a M5). Usa 16 manifest reali, un inventario simulato e risposte WinGet simulate e immediate. I tempi sono le mediane di 31 scansioni per scenario, dopo 5 esecuzioni di riscaldamento.

Nel caso standard l’archivio delle esclusioni è presente e vuoto. Quando manca, la 2.1.0 evita di attenderne la creazione. Questo spiega il calo del 98,4% in quel caso specifico. Le misure escludono i tempi di rete e di esecuzione di WinGet. Il guadagno sul tuo PC può variare.

---

## English

### What's new since 2.0.2

1. **Faster scans.** Update Center skips duplicate WinGet requests and handles cancellation more reliably while checking Windows Update drivers.
2. **Clearer explanations.** Click the **Status** column to read and copy the reason an update is blocked.
3. **More precise results.** History distinguishes successful, failed, blocked and cancelled updates from those waiting for verification or a restart.
4. **Safer updates for apps with multiple copies.** If the source, package or selected installation changes, your previous approval no longer applies.
5. **Better checks after installation.** A newer version found on another copy of the app no longer counts as a successful update of the selected copy.
6. **Local confirmation on managed PCs.** Users can review software and drivers in one summary. If the connection drops, pending approvals are revoked.
7. **Safer storage.** After an interrupted save, Update Center can recover the last valid copy of your settings and history when available.
8. **Release notes during scans.** Starting with 2.1.0, you can open **See what’s new** without interrupting the scan. To install the update, reopen the notes once the scan finishes.

### How to update

In 2.0.2, wait for any active scan to finish, then go to **Settings → Update Center updates → Check now**. Both Setup and Portable can update directly to 2.1.0 while keeping your folder, settings, history and network configuration.

If you downloaded the first build of 2.1.0, download the same package type again from this page. The built-in updater only detects newer versions.

For a new installation, choose **Setup** or run **Portable** without installing it. Both include .NET 10. The executables are not Authenticode-signed. Use the accompanying `.sha256` files to verify your downloads.

### WinGet performance · offline benchmark

- WinGet commands per scan **78 → 52 (−33.3%)**
- Detail requests **47 → 21 (−55.3%)**
- Standard scan time (empty exclusions file) **20.32 ms → 13.84 ms (−31.9%)**
- Scan time without the exclusions file **975.43 ms → 15.41 ms (−98.4%)**

The test compares the scan engine before and after the M5 optimizations (M4 to M5). It uses 16 real manifests, a simulated inventory and instant simulated WinGet responses. Times are medians of 31 scans per scenario after 5 warm-up runs.

The standard fixture has an empty exclusions file. If the file is missing, 2.1.0 skips the wait for its creation. This explains the 98.4% reduction in that specific case. The test excludes network latency and WinGet execution time. Actual gains on your PC may vary.
