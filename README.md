# Update Center 2.1.4

[![Update Center 2.1.3 con due aggiornamenti standard e uno da scegliere singolarmente](docs/images/2.1.3/aggiornamenti.png)](docs/images/2.1.3/aggiornamenti.png)

Update Center riunisce in un’unica app per Windows gli aggiornamenti di programmi, driver e runtime. Scegli tu cosa installare e confermi il riepilogo prima di iniziare.

[Scarica la versione più recente e i checksum](https://github.com/Illidan0S/UpdateCenter/releases/latest)

## Cosa è cambiato dalla 2.1.1 alla 2.1.4

### Dalla 2.1.3 alla 2.1.4

- **Nome del Portable.** Il numero di versione nel nome dell’eseguibile viene aggiornato. Al primo passaggio da una versione precedente, chiudi completamente l’app una volta dopo il riavvio. I nomi senza versione restano invariati.
- **Compatibilità WinGet.** Sono gestibili altre installazioni di Arduino IDE, Outlook per Windows, Git per Windows, Python 3.12 e Microsoft GameInput. La disponibilità dipende dalle versioni e dalle verifiche eseguite sulla copia locale.
- **Programmi con cartella versionata.** Per alcune installazioni NSIS x64 per tutti gli utenti, Update Center confronta i manifesti delle due versioni, la registrazione e le firme dell’app e del programma di rimozione. Se serve disinstallare la versione precedente, la voce parte deselezionata. Completa l’eventuale finestra di rimozione prima di autorizzare il nuovo installer. In caso di errore o annullamento può servire una reinstallazione manuale.
- **MSI per il tuo account.** In alcuni casi WinGet elenca il programma per il computer mentre Windows Installer lo gestisce solo per l’utente corrente. Con installazione silenziosa attiva, Update Center confronta le registrazioni, i file locali e i due pacchetti firmati. Il controllo può scaricare un MSI di massimo 8 MiB durante la scansione. Se tutte le prove coincidono, la voce è disponibile con conferma separata. Chiudi le app collegate. La sostituzione può aggiornare il PATH utente e le associazioni dei file. In caso di errore dopo la rimozione può servire una reinstallazione.
- **App MSIX collegate a un MSI di sistema.** Per alcune app x64 firmate da Microsoft, attiva gli aggiornamenti silenziosi e scegli **Verifica MSI → Scarica e verifica**. Il controllo scarica fino a 384 MiB e confronta l’MSI già installato, il pacchetto registrato per l’utente, il servizio e la versione proposta. WinGet può scaricare di nuovo il file durante l’aggiornamento. Se la verifica riesce, seleziona la voce e conferma separatamente. Prima salva il lavoro e chiudi le app collegate. Il servizio può interrompersi e Windows può chiedere autorizzazione o un riavvio.
- **Scegli copia.** Se sono presenti due registrazioni di Cursor o due versioni di CrystalDiskMark, apri **Scegli copia** nella riga del programma. L’app permette di selezionare la copia attiva di Cursor e la versione 9 di CrystalDiskMark solo quando può identificarle con certezza.
- **Conferme e verifiche.** Git può chiedere il consenso UAC. Per GameInput occorre confermare la rimozione della versione precedente. Se cambia la registrazione dopo la scelta, ripeti la scansione prima di riprovare.

[Note della 2.1.4 in italiano e inglese](docs/RELEASE-2.1.4.md)

### Dalla 2.1.2 alla 2.1.3

- **Scansione.** La ricerca dei driver inizia appena è pronto l’inventario dei dispositivi, mentre proseguono i controlli dei programmi e dei dischi. La stima facoltativa delle dimensioni per i download selezionati viene richiesta quando rivedi la selezione.
- **Controlli mirati.** Controlla solo i driver conservando le scelte sui programmi. In **Dettagli scansione** vedi quali fonti hanno risposto, la durata dei controlli e la differenza tra ultimo tentativo e ultima scansione completa. Puoi riprovare i controlli falliti.
- **Scelta nell’elenco.** **Seleziona standard** agisce sulle righe standard visibili. Le voci con avvertenze restano inizialmente deselezionate in **Da scegliere singolarmente**. Se un filtro nasconde qualche scelta, l’elenco lo segnala. Con **Rivedi selezione** controlli e confermi il piano di installazione.
- **Interfaccia.** La Home mette in evidenza l’azione disponibile. Hardware e gestione della rete si trovano in **Strumenti**. La vista avanzata mostra le colonne aggiuntive e le finestre di conferma usano etichette specifiche per le azioni.
- **Rimanda 7 giorni.** Per i programmi idonei puoi rinviare una singola versione. In **Rimandati** puoi mostrarla di nuovo in anticipo.
- **Cronologia.** Apri **Cosa è cambiato** per confrontare le ultime due scansioni complete senza avvisi. La pulizia della cronologia conserva le verifiche in sospeso.
- **Strumenti → Hardware.** Puoi controllare gli aggiornamenti ordinari di Windows separatamente. L’installazione resta in Windows Update.

[Note della 2.1.3 in italiano e inglese](docs/RELEASE-2.1.3.md)

### Dalla 2.1.1 alla 2.1.2

- **Aggiornamenti software.** Quando riconosce la lingua installata, Update Center la confronta con gli installer disponibili. Se l’impronta SHA-256 diverge da quella del manifesto WinGet, blocca il file. Un’eventuale versione intermedia deve superare gli stessi controlli.
- **Home e conferma.** Le tabelle ultrawide si concentrano sulle azioni disponibili. Il riepilogo di installazione offre più spazio all’elenco.
- **Driver e chipset.** L’inventario mostra anche i dispositivi senza driver. Sui modelli supportati confronta le versioni con le fonti ufficiali disponibili. In **Da verificare** trovi il collegamento al supporto quando disponibile. Update Center installa automaticamente solo i driver idonei offerti da Windows Update, dopo la tua conferma.
- **App dei produttori.** Dai dettagli e dalle opzioni avanzate puoi aprire NVIDIA App, AMD Software: Adrenalin Edition o Logitech G HUB, se presenti e verificati. Altrimenti trovi la pagina ufficiale. La gestione delle GPU resta al produttore.

[Note della 2.1.2 in italiano e inglese](docs/RELEASE-2.1.2.md) · [Limiti dei profili driver](docs/DRIVER-CATALOG-V1.md)

Già dalla 2.1.1 puoi mettere in pausa la coda o annullare gli aggiornamenti rimanenti. L’operazione in corso termina e viene verificata. La cronologia registra gli esiti e la finestra di avanzamento mantiene visibili i comandi e i dettagli. [Note della 2.1.1](docs/RELEASE-2.1.1.md)

## Tempi di scansione

| Misura | 2.1.2 | 2.1.3 |
|---|---:|---:|
| Scansione completa sullo stesso PC | 166,94 s | **149,57 s** |
| Prima riga sullo stesso PC | 85,37 s | 87,13 s |
| Scansione completa con fonti simulate | 729 ms | **635 ms** |

Le misure sono mediane di quattro scansioni reali e 21 simulate per versione. Le scansioni reali hanno restituito le stesse 27 offerte. Cache, rete e carico del PC possono cambiare i tempi. [Come riprodurre le prove](Tests/Compare213/README.md) · [Benchmark storico di WinGet nella 2.1.0](docs/RELEASE-2.1.0.md)

## Schermate

Catture di Update Center 2.1.3 con programmi, dispositivi e risultati dimostrativi. Seleziona una schermata per ingrandirla.

| Home | Driver e chipset |
|:---:|:---:|
| [![Home con accesso ai risultati e dettagli della scansione](docs/images/2.1.3/home.png)](docs/images/2.1.3/home.png) | [![Inventario con filtri e pulsante Controlla driver](docs/images/2.1.3/driver.png)](docs/images/2.1.3/driver.png) |

| Hardware e verifica di Windows | Cronologia |
|:---:|:---:|
| [![Hardware con controllo separato di Windows Update](docs/images/2.1.3/hardware.png)](docs/images/2.1.3/hardware.png) | [![Cronologia con Cosa è cambiato](docs/images/2.1.3/cronologia.png)](docs/images/2.1.3/cronologia.png) |

| Gestione rete |
|:---:|
| [![Gestione rete nel menu Strumenti con PC dimostrativi](docs/images/2.1.3/rete-locale.png)](docs/images/2.1.3/rete-locale.png) |

<details>
<summary>Confronto visivo fra 2.1.2 e 2.1.3</summary>

| Schermata | 2.1.2 | 2.1.3 |
|:---|:---:|:---:|
| Home | [![Home della 2.1.2](docs/images/2.1.2/home.png)](docs/images/2.1.2/home.png) | [![Home della 2.1.3](docs/images/2.1.3/home.png)](docs/images/2.1.3/home.png) |
| Aggiornamenti | [![Un unico elenco nella 2.1.2](docs/images/2.1.2/aggiornamenti.png)](docs/images/2.1.2/aggiornamenti.png) | [![Scelte individuali con avviso nell’elenco della 2.1.3](docs/images/2.1.3/aggiornamenti.png)](docs/images/2.1.3/aggiornamenti.png) |

Entrambe le versioni mostrano le stesse tre offerte, fra cui Futuremark SystemInfo. [Come riprodurre il confronto](Tests/Compare213/README.md)

</details>

## Come aggiornare

Dalla **2.1.3**, **2.1.2**, **2.1.1**, **2.1.0 corretta**, **2.0.2** e **2.0.0 corretta**, usa **Impostazioni → Aggiornamenti di Update Center → Controlla ora** per cercare l’ultima versione pubblicata. L’app mantiene il formato Setup o Portable, le impostazioni, la cronologia e gli abbinamenti di rete.

Per le altre versioni segui le [istruzioni di aggiornamento manuale](docs/RELEASE-2.1.4.md#come-aggiornare).

## Prima installazione

- **Setup** installa Update Center nel tuo profilo Windows e aggiunge il collegamento al menu Start.
- **Portable** si avvia senza installazione. Salva il file in una cartella in cui puoi scrivere e tienilo lì per gli aggiornamenti successivi.

Entrambi i formati includono .NET 10 e salvano i dati in `%LOCALAPPDATA%\UpdateCenter`. Gli eseguibili sono privi di firma digitale Authenticode. Scaricali dalla [pagina ufficiale su GitHub](https://github.com/Illidan0S/UpdateCenter/releases/latest), dove trovi anche i checksum SHA-256.

## Come usare Update Center

1. Premi **Avvia scansione**.
2. Apri **Aggiornamenti** e controlla le versioni proposte. Se hai più installazioni dello stesso programma, usa **Scegli copia** quando disponibile.
3. Scegli i programmi da aggiornare. Leggi le avvertenze per le voci da confermare e premi **Rivedi selezione**.
4. Controlla il riepilogo e conferma. Puoi mettere in pausa la coda dopo l’elemento in corso.
5. Apri **Cronologia** per controllare i risultati e gli eventuali passaggi ancora necessari.

## Altre funzioni

- Aggiornamenti software tramite WinGet e gestione dei programmi aperti che impediscono l’installazione.
- Ricerca di driver compatibili e diagnosi dei problemi segnalati da Gestione dispositivi. BIOS, UEFI e firmware sono esclusi dall’installazione automatica.
- Gestione dei runtime condivisi, tra cui Visual C++, .NET, DirectX e WebView2.
- Riepilogo di processore, scheda video, memoria e stato delle unità di archiviazione.
- Gestione dei PC in rete locale tramite Controller e Agent, con autorizzazione e revoca dei dispositivi.

## Requisiti e privacy

- Windows 10 o 11 a 64 bit, su edizioni e build compatibili, e connessione Internet.
- [WinGet](https://learn.microsoft.com/it-it/windows/package-manager/winget/) per gli aggiornamenti dei programmi.
- Privilegi di amministratore solo per le operazioni che li richiedono.

Update Center conserva cronologia e log sul PC, non raccoglie telemetria e chiede conferma prima di riavviare Windows.

[Licenza MIT](LICENSE) · [Guida per gli sviluppatori](docs/SVILUPPO.md)
