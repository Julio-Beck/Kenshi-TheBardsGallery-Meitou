# The Bard's Gallery — Design v1 & Validação da API MeitouClient

Documento técnico baseado na especificação oficial do **MeitouClient** (`VlcekM/MeitouClient`, `v0.59.2` / API `11`, `docs/modding.md` e `docs/modding-status-effects.md`).

## 1. APIs nativas do MeitouClient validadas

| Recurso | API MeitouClient | Observações |
| --- | --- | --- |
| **Áudio 3D posicional** | `ModContext.PostSound(sound, EffectAnchor, out SoundHandle, volume)` | Aceita arquivos `.wav` **16-bit PCM** de até **20 s** relativos à pasta do mod. Usa o bus SFX (`59927CD0`), respeita o slider de SFX, pause ducking e atenuação linear até `1000` unidades. Suporta `handle.Stop(fadeSeconds)`. |
| **Animação sincronizada** | `CharacterCold.ModClip = new ModClip(name, until) { Start, Rate }` | Usa o tick `Start` para manter o clipe sincronizado entre todos os clientes no multiplayer (`AnimationProxy`). |
| **Skill própria** | `ModContext.AddSkill(new ModSkill(...))` | Adiciona a habilidade `Bard` / `Music` diretamente na ficha do personagem. |
| **Buffs em área** | `ModContext.AddStatusEffect(new StatusEffect(...))` | Id prefixado (`the_bards_gallery.*`), valores em `Terms`, `Tone = Good`, `Stacking = Refresh`, `Tags`, persistência e replicação nativas. |
| **Comandos MP** | `ModContext.RegisterCommand<T>(name, codec, allow)` | Cliente → servidor (`<mod id>:<name>`). Ao chamar `Enqueue` em cliente conectado, envia ao servidor com `SimCommand.Seat` autenticado pela conexão. |
| **Estado MP (late-join)** | `ModContext.RegisterSnapshotExtra<T>(name, codec)` | Servidor → clientes via `WorldSnapshot.ModExtras`. Permite que jogadores que chegam no meio da música comecem a ouvir no ponto certo. |
| **UI & Settings** | `MeitouUi` + `AddSettings` + `AddKeyAction` | Painel para escolher instrumento/música/tocar/parar e opções de volume, raio, XP e interrupção por movimento. |

> **Nota de paridade MP:** mods com conteúdo sincronizado (`.mod`, `AddSkill`, `AddStatusEffect`, `RegisterCommand`, `RegisterSnapshotExtra`) fazem parte do hash de paridade de mods do servidor — cliente e servidor usam a mesma versão do mod.

## 2. Estratégia de áudio (sem DLL nativa extra)

Como `PostSound` toca `.wav` 16-bit PCM (até 20 s) nativamente em Windows, Linux e macOS:

1. **Amostras curtas por instrumento** (`audio/<instrument>/<note>.wav`, ex.: `cornet/C4.wav`, `lute/G3.wav`): o `PerformanceScheduler` dispara os eventos `NoteEvent` extraídos de arquivos `.mid` no tempo exato baseado em `StartTick`.
2. **Stems/loops curtos (opcional)** (`<= 20 s`) para músicas pré-renderizadas ou fanfarras rápidas.
3. **Nenhuma transmissão de áudio pela rede:** apenas `{ characterId, instrumentId, songId, startTick, isLooping }` cruza o servidor.

## 3. Loop de jogabilidade v1

### Instrumentos iniciais
| ID | Nome | Nível mín. | Raio (u) | Buff |
| --- | --- | ---: | ---: | --- |
| `cornet` | Cornet | 1 | 380 | `the_bards_gallery.rallied` (moral / combate leve) |
| `drum` | War Drum | 1 | 450 | `the_bards_gallery.march_tempo` (velocidade / ritmo) |
| `flute` | Reed Flute | 5 | 320 | `the_bards_gallery.calm_breath` (recuperação / descanso) |
| `lute` | Desert Lute | 10 | 350 | `the_bards_gallery.tavern_cheer` (trabalho / moral) |
| `shamisen` | Ashlands Shamisen | 20 | 400 | `the_bards_gallery.keen_focus` (foco / destreza) |

### Fórmula de XP e Plateia
- A cada intervalo de avaliação (ex.: `60` ticks de simulação):
  - `baseXp = 4.0` (escalado por multiplicador de dificuldade da música)
  - `audienceWeight = sum(players * 1.5 + npcs * 0.5)` dentro do raio do instrumento
  - `audienceMultiplier = 1.0 + log2(1.0 + min(audienceWeight, 31.0))` (retornos decrescentes: tocar para 1 amigo já recompensa muito, uma taverna cheia é ótimo, e multidões de 500 NPCs não quebram a curva).
- **Chance de desafinar:** em níveis baixos (especialmente com a corneta!), há chance determinística de deslocar uma nota em ±1 semitom, caindo suavemente até 0% no nível 50+.
- **Buff para ouvintes:** aplicado com `Stacking = Refresh` e duração um pouco maior que o intervalo de atualização (tag `derived`), garantindo que suma naturalmente se a música parar ou o mod for removido.

## 4. Próximos passos após o scaffold

1. Adicionar o arquivo `.mod` (FCS) com os 5 itens de instrumento equipáveis + receitas/vendedores em bares.
2. Produzir os modelos 3D / ícones e as amostras `.wav` 16-bit PCM livres de copyright para cada instrumento.
3. Ligar as chamadas exatas do adaptador `TheBardsGallery` (com teste in-game no MeitouClient `--server --listen` + cliente conectado).
4. Adicionar suporte a **modo banda** (dois ou mais jogadores tocando faixas diferentes sincronizadas no mesmo `StartTick`).
