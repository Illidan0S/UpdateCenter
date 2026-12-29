# Update Center

Update Center riunisce in un’unica app per Windows il controllo di programmi, driver e runtime. Puoi scegliere gli aggiornamenti, leggere gli avvisi e confermare l’installazione dal riepilogo.

**Versione stabile 2.1.4** · [Scarica Setup o Portable](https://github.com/Illidan0S/UpdateCenter/releases/latest)

## Funzionalità

- **Programmi e runtime** — Cerca aggiornamenti tramite WinGet e controlla i runtime condivisi, tra cui .NET, Visual C++ e WebView2. Puoi rimandare le versioni idonee e riprenderle dall’elenco.
- **Driver e chipset** — Verifica i dispositivi e segnala i problemi dei driver. Puoi installare i driver idonei proposti da Windows Update dopo averli confermati. BIOS, UEFI e firmware sono esclusi dall’installazione automatica.
- **Installazione e cronologia** — Controlli il riepilogo prima di avviare gli aggiornamenti. Durante il lavoro puoi mettere in pausa la coda o annullare gli aggiornamenti rimanenti. La cronologia conserva gli esiti.
- **Hardware** — Consulta processore, scheda video, memoria e stato delle unità di archiviazione. Da **Strumenti → Hardware** puoi verificare anche gli aggiornamenti ordinari di Windows e aprire Windows Update per installarli.
- **Rete locale** — Gestisci altri PC con Controller e Agent. Puoi autorizzare i dispositivi e revocare l’accesso.

## Migliorie dalla 2.1.3 alla 2.1.4

| Funzione | 2.1.3 | Novità nella 2.1.4 |
| --- | --- | --- |
| **Aggiornamenti WinGet** | Sul PC di prova erano selezionabili subito 13 aggiornamenti su 27. L’app ne preselezionava 12. | Selezionabili subito **22 su 27 (+69,2%)**. Preselezionati **18 (+50%)**. |
| **Più copie di un programma** | Le copie da verificare richiedevano una scelta manuale. | L’app sceglie la copia se i controlli ne confermano una sola come aggiornabile. Con più copie idonee puoi scegliere dalla tabella principale. |
| **Disinstallazione delle altre copie** | La finestra serviva a scegliere la copia da aggiornare. | **Gestisci copie** verifica se puoi rimuovere un’installazione indipendente. La rimozione richiede un consenso separato. |
| **Avanzamento della scansione** | La Home mostrava lo stato generale e la barra. | La Home indica anche quanti controlli sono riusciti e quali sono ancora in corso. |
| **Controllo di una singola offerta** | Per riprovare un’offerta bloccata serviva una nuova scansione. | **Ricontrolla** ripete la verifica della singola offerta WinGet e conserva le altre selezioni. |
| **Rivedi selezione** | La finestra poteva occupare troppo spazio con molte righe. | La finestra si adatta al monitor. Scorri l’elenco mantenendo i pulsanti in vista. Gli avvisi comuni sono raggruppati. |
| **Batteria** | Controlli di alimentazione per driver e componenti importanti. | Avviso nel riepilogo se il portatile è scollegato e la carica è **sotto il 30%**. |
| **Nome del Portable** | Dopo l’aggiornamento il file poteva conservare il vecchio numero di versione. | Il nome ufficiale segue la versione installata. L’app conserva i nomi personalizzati. |

Dopo verifiche aggiuntive, una prova isolata è arrivata a **24 aggiornamenti gestibili su 27**. Le prove sullo stesso PC hanno simulato l’avvio degli installer. I risultati dipendono dal PC e dalle offerte disponibili. [Note complete della 2.1.4](docs/RELEASE-2.1.4.md)

## Schermate della 2.1.4

| Home | Rivedi selezione |
|:---:|:---:|
| [![Home durante la scansione, con i controlli completati e in corso](docs/images/2.1.4/home.png)](docs/images/2.1.4/home.png) | [![Riepilogo degli aggiornamenti con avvisi su batteria e rimozione](docs/images/2.1.4/rivedi-selezione.png)](docs/images/2.1.4/rivedi-selezione.png) |

Schermate con dati dimostrativi. Seleziona un’immagine per ingrandirla.

## Installazione e aggiornamento

- **Setup** installa l’app nel profilo Windows. **Portable** si avvia senza installazione da una cartella in cui puoi scrivere.
- **Se usi già Update Center**, apri **Impostazioni → Aggiornamenti di Update Center → Controlla ora**. L’app propone lo stesso formato per le versioni pubbliche supportate. [Versioni compatibili e aggiornamento manuale](docs/RELEASE-2.1.4.md#come-aggiornare)
- **Dopo l’avvio**, premi **Avvia scansione**, scegli gli aggiornamenti e apri **Rivedi selezione**.

Serve Windows 10 o 11 a 64 bit. I pacchetti includono .NET 10. Gli aggiornamenti dei programmi usano WinGet. Gli eseguibili sono privi di firma Authenticode. Puoi controllarli con i file SHA-256 pubblicati nella [pagina della release](https://github.com/Illidan0S/UpdateCenter/releases/latest).

Update Center conserva cronologia e log sul PC e non raccoglie telemetria.

[Licenza MIT](LICENSE) · [Guida per gli sviluppatori](docs/SVILUPPO.md) · [Release precedenti](https://github.com/Illidan0S/UpdateCenter/releases)
