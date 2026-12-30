# The Bard's Gallery

Mod de **instrumentos musicais multiplayer** para **Kenshi** no **MeitouClient**.

Equipe um instrumento (corneta, alaúde, flauta, tambor, shamisen), escolha uma música e toque em tempo real com **áudio 3D de proximidade**, **sincronização no MP**, **habilidade musical com desbloqueio de músicas**, **bônus de XP por tamanho da plateia** e **buffs em área** para quem está ouvindo.

> **Exemplo clássico:** pegar uma corneta na taverna do Hub, mandar tocar um `.mid` customizado (como a abertura da *Grande Família*) enquanto o servidor inteiro ouve e ganha buff de moral.

## Arquitetura

- **`src/TheBardsGallery.Core`** (`net10.0`, C# puro, sem dependência da engine):
  - Catálogo de instrumentos e músicas iniciais livres de direitos autorais
  - Parser de MIDI padrão (`.mid`, formatos 0 e 1) para tocar qualquer música usando os timbres `.wav` dos instrumentos
  - Agendador sincronizado por tick (`PerformanceScheduler`) para manter todos os clientes MP no mesmo compasso
  - Regras de progressão (nível 1–100, XP escalando com plateia com retornos decrescentes, chance de desafinar em níveis baixos, desbloqueio de músicas)
  - Protocolo binário compacto para comandos de rede e snapshot de performances ativas (quem entra no meio da música já entra sincronizado)
  - Motor de simulação determinístico (`BardSimulationEngine`) e serialização de save
- **`src/TheBardsGallery`** (`net10.0`, adaptador `Meitou.References 0.59.2`):
  - Integração com `AddSkill`, `AddStatusEffect`, `RegisterCommand`, `RegisterSnapshotExtra`, `PostSound`, `ModClip`, `AddSettings` e UI nativa do Meitou
- **`tests/TheBardsGallery.Tests`** (xUnit):
  - Testes unitários de catálogo, MIDI parser, scheduler MP, progressão/XP, codecs binários e engine de simulação

## Músicas customizadas (`.mid` / `.wav`)

Para evitar problemas de direitos autorais na distribuição, o mod inclui apenas composições livres/originais. Você (ou o dono do servidor) pode colocar arquivos `.mid` ou `.wav` (16-bit PCM, até 20s por amostra) na pasta `mod/TheBardsGallery/songs/custom/`.

Consulte [`docs/DESIGN_V1.md`](docs/DESIGN_V1.md) para os detalhes técnicos e APIs verificadas do MeitouClient.
