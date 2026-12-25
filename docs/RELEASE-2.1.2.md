## Italiano

### Novità della 2.1.2

- **Lingua del programma.** Quando è possibile identificarla, Update Center confronta la lingua della copia installata con quella degli installer disponibili. Per programmi come WinRAR evita di forzare un cambio di lingua.
- **Integrità dei download.** Se il file pubblicato e il manifesto WinGet riportano impronte SHA-256 incompatibili, quel file resta bloccato. Per programmi come Ultimate Vocal Remover l’app può valutare una versione intermedia compatibile. Ogni alternativa deve superare i controlli previsti. Se manca un file idoneo, la cronologia ne spiega il motivo.
- **Home ultrawide.** Le tabelle danno spazio agli aggiornamenti che puoi eseguire dall’app. Le voci da controllare manualmente restano consultabili nella pagina Aggiornamenti.
- **Riepilogo prima dell’installazione.** La tabella usa più spazio e riduce lo scorrimento. Quando lo spazio è limitato puoi passare dall’elenco ai controlli senza perdere la selezione.

### Driver e chipset

Cerca in una sola tabella i dispositivi rilevati da Windows, compresi quelli senza un driver associato. Ogni istanza ha la sua riga. Filtra per categoria e stato oppure apri i dettagli per controllare fonte, versione e problemi segnalati da Windows. Se Windows Update non offre un driver, altre fonti potrebbero avere versioni diverse. Una verifica incompleta resta indicata come tale.

Per alcuni dispositivi Update Center consulta anche fonti ufficiali, tra cui AMD per i chipset supportati. Le fonti disponibili variano secondo il modello. Una versione di riferimento o un numero più alto non bastano a dimostrare la compatibilità. In **Da verificare** apri i dettagli per controllare la fonte e raggiungere la pagina ufficiale, quando disponibile.

**L’installazione automatica dei driver è limitata alle offerte idonee di Windows Update**, dopo la tua conferma. La copertura è parziale e non equivale a quella di Driver Easy. Per GPU e componenti associati usa lo strumento del produttore. Dai dettagli o dalle opzioni avanzate puoi aprire NVIDIA App, AMD Software: Adrenalin Edition o Logitech G HUB se l’app installata supera i controlli sul percorso, sulla firma e sull’editore. In alternativa trovi la pagina ufficiale.

- La grafica è distinta dal chipset. Il numero di versione del pacchetto AMD e le versioni dei singoli componenti sono indicati separatamente.
- Il controllo audio riguarda il driver di base. Gli effetti e l’app del produttore restano separati. Wi-Fi e Bluetooth sono identificati in modo indipendente.
- La distribuzione ordinaria non abilita gli aggiornamenti diretti sperimentali dei produttori. Installazione e recupero su hardware reale non sono stati collaudati per questi profili. Windows Update mantiene il proprio percorso. BIOS e firmware sono esclusi.

### Come aggiornare

Dalla **2.1.1**, dalla **2.1.0 corretta** e dalla **2.0.2** apri **Impostazioni → Aggiornamenti di Update Center → Controlla ora**. L’app propone lo stesso formato in uso, Setup o Portable. Abbiamo verificato offline sei passaggi diretti e tre ripristini Portable con pacchetti reali, profili di prova e risposte del servizio simulate. Non abbiamo eseguito Setup con UAC né un aggiornamento in produzione.

**Sicurezza.** Come nella 2.1.1, Setup e Portable sono senza firma Authenticode. Usa solo [questa release ufficiale](https://github.com/Illidan0S/UpdateCenter/releases/tag/v2.1.2). I file `.sha256` e il manifesto `UpdateCenter-v2.1.2-update.json` riportano le impronte dei due eseguibili. Il controllo di integrità dipende dal repository ufficiale e non certifica l’identità dell’editore.

Per altre versioni usa il pacchetto ufficiale dello stesso formato. Verifica lo SHA-256 nel file .sha256 prima di procedere. Gli eseguibili sono privi di firma Authenticode. Con Setup mantieni lo stesso account e la stessa cartella. Con Portable chiudi l’app e conserva una copia del file precedente prima di sostituirlo.

---

## English

### What’s new in 2.1.2

- **Program language.** When the language of an installed program can be identified, Update Center compares it with available installers. For programs such as WinRAR this helps avoid an unwanted language change.
- **Download integrity.** If the published file and the WinGet manifest have conflicting SHA-256 hashes, that file remains blocked. For programs such as Ultimate Vocal Remover, the app can evaluate a compatible intermediate version. Each alternative must pass the usual checks. If no suitable file is available, check History for the reason.
- **Ultrawide Home.** The tables focus on updates you can perform in the app. Items requiring manual attention remain available on the Updates page.
- **Confirmation before installation.** A larger table reduces scrolling. On smaller windows you can switch between the list and the checks without losing your selection.

### Drivers and chipset

Search a single table of devices detected by Windows, including devices with no associated driver. Each instance has its own row. Filter by category and status or open the details to see the source, version and problems reported by Windows. If Windows Update offers no driver, other sources may have different versions. Incomplete checks are explicitly labeled.

For selected devices, Update Center also checks official sources, including AMD for supported chipsets. Coverage varies by model. A reference version or a higher number alone cannot establish compatibility. Open the details of an item requiring review to see the source and visit the official page when available.

**Automatic driver installation is limited to eligible Windows Update offers**, after your confirmation. Coverage is partial and is not equivalent to Driver Easy. Use the vendor’s tool for GPUs and related components. Details and advanced options can open NVIDIA App, AMD Software: Adrenalin Edition or Logitech G HUB when the installed application passes path, signature and publisher checks. Otherwise, use the official website.

- Graphics and chipset are handled separately. The AMD package version is distinct from the version of each component.
- The audio check covers the base driver. Effects and the vendor app are separate. Wi-Fi and Bluetooth are identified independently.
- The standard release keeps experimental direct vendor updates disabled. Installation and recovery on real hardware have not been tested for these profiles. Windows Update retains its own process. BIOS and firmware are excluded.

### How to update

From **2.1.1**, **corrected 2.1.0** or **2.0.2**, open **Settings → Update Center updates → Check now**. The app offers the matching Setup or Portable package. We checked six direct migration paths and three Portable rollbacks offline with actual packages, isolated test profiles and simulated service responses. We did not run Setup with UAC or perform a production upgrade.

**Security.** As in 2.1.1, Setup and Portable have no Authenticode signature. Use only [this official release](https://github.com/Illidan0S/UpdateCenter/releases/tag/v2.1.2). The `.sha256` files and `UpdateCenter-v2.1.2-update.json` manifest contain the executable hashes. Integrity checks rely on the official repository and do not certify publisher identity.

For other versions use the official package of the same type. Check the SHA-256 against its .sha256 file before proceeding. The executables have no Authenticode signature. For Setup, use the same account and folder. For Portable, close the app and back up the previous file before replacing it.
