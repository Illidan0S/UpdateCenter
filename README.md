# Update Center 2.1.1

[![Update Center 2.1.0 in tema scuro con cinque aggiornamenti dimostrativi](docs/images/2.1.0/aggiornamenti-scuro.png)](docs/images/2.1.0/aggiornamenti-scuro.png)

Update Center riunisce in un’unica app per Windows gli aggiornamenti di programmi, driver e runtime. Scegli tu cosa installare e confermi il riepilogo prima di iniziare.

[Scarica Setup](https://github.com/Illidan0S/UpdateCenter/releases/download/v2.1.1/UpdateCenter-Setup-v2.1.1.exe) · [Scarica Portable](https://github.com/Illidan0S/UpdateCenter/releases/download/v2.1.1/UpdateCenter-v2.1.1-Portable.exe) · [Note di rilascio e checksum](https://github.com/Illidan0S/UpdateCenter/releases/tag/v2.1.1)

## Novità della 2.1.1

- **Pausa della coda.** Quando la pausa è confermata, serve un comando esplicito per riprendere. Se il segnale di pausa scompare o il collegamento si interrompe, la coda si ferma e conserva gli esiti.
- **Annulla rimanenti.** L’aggiornamento in corso termina e viene verificato. Dopo la conferma, gli altri aggiornamenti e i nuovi tentativi restano fermi.
- **Avanzamento.** La tabella lascia più spazio alle righe e mantiene a portata di mano i comandi e i dettagli.
- **Home.** Sulle finestre ultrawide il riepilogo è a sinistra e gli aggiornamenti a destra. La disposizione si adatta anche alle dimensioni standard.

[Note in italiano e inglese](docs/RELEASE-2.1.1.md) · [Compatibilità dell’aggiornamento](docs/COMPATIBILITA-UPDATER-2.1.1.md) · [Novità della 2.1.0](docs/RELEASE-2.1.0.md)

## Prestazioni della scansione WinGet

| Benchmark offline | Prima (M4) | Dopo (M5) | Variazione |
|:---|---:|---:|---:|
| Comandi WinGet per scansione | 78 | **52** | −33,3% |
| Richieste di dettagli | 47 | **21** | −55,3% |
| Tempo con archivio vuoto (standard) | 20,32 ms | **13,84 ms** | −31,9% |
| Tempo senza archivio delle esclusioni | 975,43 ms | **15,41 ms** | −98,4% |

Il test confronta il motore prima e dopo le ottimizzazioni M5 (da M4 a M5). Usa 16 manifest reali, un inventario simulato e risposte WinGet simulate e immediate. I tempi sono le mediane di 31 scansioni per scenario, dopo 5 esecuzioni di riscaldamento.

Nel caso standard l’archivio delle esclusioni è presente e vuoto. Quando manca, la 2.1.0 evita di attenderne la creazione. Questo spiega il calo del 98,4% in quel caso specifico. Le misure escludono i tempi di rete e di esecuzione di WinGet. Il guadagno sul tuo PC può variare.

## Schermate

Il PC dietro Update Center monta un **AMD Ryzen 7 7800X3D**, **32 GB di RAM** e una **NVIDIA GeForce RTX 4070 Ti** collegata al monitor **Odyssey G85SB** (**3440 × 1440 a 175 Hz**).

Temperature, utilizzo e altri dati sono dimostrativi. La schermata LAN usa indirizzi IP riservati agli esempi. Seleziona una schermata per ingrandirla.

| Aggiornamenti · tema chiaro | Informazioni hardware | Gestione LAN |
|:---:|:---:|:---:|
| [![Selezione degli aggiornamenti in tema chiaro](docs/images/2.1.0/aggiornamenti-chiaro.png)](docs/images/2.1.0/aggiornamenti-chiaro.png) | [![Hardware in tema scuro con Ryzen 7 7800X3D, 32 GB di RAM, RTX 4070 Ti e schermo a 175 Hz](docs/images/2.1.0/hardware.png)](docs/images/2.1.0/hardware.png) | [![PC autorizzati e aggiornamenti nella rete locale](docs/images/2.1.0/rete-locale.png)](docs/images/2.1.0/rete-locale.png) |

## Come aggiornare

Puoi passare direttamente alla 2.1.1 dalla **2.1.0 corretta**, dalla **2.0.2** e dalla **2.0.0 corretta**, sia con Setup sia con Portable. Attendi la fine delle operazioni in corso, poi apri **Impostazioni → Aggiornamenti di Update Center → Controlla ora** e conferma. L’app conserva impostazioni, cronologia e abbinamenti di rete.

Se usi la 2.0.1 ritirata, la prima edizione della 2.0.0 o della 2.1.0, oppure una versione 1.x, segui le [istruzioni per l’aggiornamento manuale](docs/RELEASE-2.1.1.md#come-aggiornare).

## Prima installazione

- **Setup** installa Update Center nel tuo profilo Windows e aggiunge il collegamento al menu Start.
- **Portable** si avvia senza installazione. Salva il file in una cartella in cui puoi scrivere e tienilo lì per gli aggiornamenti successivi.

Entrambe le versioni includono .NET 10 e salvano i dati in `%LOCALAPPDATA%\UpdateCenter`. I file della 2.1.1 sono privi di firma digitale Authenticode. Scaricali dalla [pagina ufficiale su GitHub](https://github.com/Illidan0S/UpdateCenter/releases/tag/v2.1.1), dove trovi anche i checksum SHA-256.

## Come usare Update Center

1. Premi **Avvia scansione**.
2. Apri **Aggiornamenti** e controlla le versioni proposte. Se hai più installazioni dello stesso programma, usa **Scegli copia** quando disponibile.
3. Seleziona gli elementi che vuoi aggiornare e premi **Aggiorna selezionati**.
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
