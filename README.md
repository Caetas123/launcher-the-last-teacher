# The Last Teacher Launcher

Launcher Windows x64 de The Last Teacher.

[![Baixar versão mais recente para Windows x64](https://img.shields.io/badge/Baixar_vers%C3%A3o_mais_recente-Windows_x64-0969da?style=for-the-badge)](https://github.com/Caetas123/launcher-the-last-teacher/releases/latest/download/TheLastTeacher-Setup-win-x64.exe)

[Notas da versão mais recente](https://github.com/Caetas123/launcher-the-last-teacher/releases/latest) · [Histórico de versões na aba Tags](https://github.com/Caetas123/launcher-the-last-teacher/tags)

O projeto Unity e os arquivos baixados pelo launcher são publicados em [game-the-last-teacher](https://github.com/Caetas123/game-the-last-teacher).

## Desenvolvimento

- Execute `dotnet run --project Tests -c Release` para testar instalação, atualizações incrementais e reparo.
- Execute `pwsh -File scripts/build-installer.ps1` com o SDK .NET 10 e o Inno Setup 6 para gerar o instalador.
- O trailer fica em [Desktop/Media/trailer.mp4](Desktop/Media/trailer.mp4) e acompanha o instalador. Ao trocá-lo, use MP4 com vídeo H.264 e áudio AAC e atualize [a capa](Desktop/Media/trailer-poster.png) com um quadro do vídeo. Ela aparece quando a reprodução automática está desativada ou o Windows não consegue reproduzir o vídeo.

`Desktop` contém a interface Windows. `Core` verifica o manifesto assinado do jogo e instala somente os blocos que faltam. `ReleaseTool` mantém o empacotamento e a verificação usados pela publicação do jogo. A chave de assinatura fica no repositório do jogo.

## Publicação

Abra os PRs em `Developer` e promova para `main` depois que os testes passarem. O workflow **Windows launcher** decide quais etapas executar pelos arquivos alterados.

- Alterações apenas no `README.md` ou em `docs/` ficam fora do workflow. Nesses casos, é esperado que o commit não tenha uma execução na aba **Actions**.
- Alterações em `Tests/` rodam os testes. Alterações em `ReleaseTool/` compilam a ferramenta de empacotamento.
- Alterações em `Desktop/`, no instalador ou nas notas e versão do launcher geram o instalador. Alterações em `Core/` ou nas configurações compartilhadas passam pelas três etapas.
- Em `main`, a release é publicada quando os arquivos que entram na distribuição mudam. O workflow confere a versão antes de montar o instalador. A release inclui o instalador. A versão de transição 1.1.13 também inclui o catálogo para os launchers anteriores.

As notas do jogo vêm do manifesto da release do jogo. Desde a versão 1.1.13, o launcher lê as notas no catálogo do repositório pela tag da última release pública. Assim, o jogador pode ver as notas novas antes de instalar uma versão nova. Quando a consulta falha, o aplicativo usa as notas salvas ou as que vieram no instalador. Ao instalar uma versão nova por cima da anterior, são preservados os dados do jogador e a pasta do jogo.

## Notas do launcher / Launcher patch notes

### Português (Brasil)

1. Em [`launcher-version.txt`](launcher-version.txt), informe a nova versão no formato `MAJOR.MINOR.PATCH`, como `1.1.10`.
2. Adicione uma entrada no início de [`patch-notes/launcher.json`](patch-notes/launcher.json). Use o mesmo número em `version`, a data da release em `published` (`AAAA-MM-DD`) e as listas `portuguese` (PT-BR) e `english` com os mesmos itens traduzidos. Mantenha até as 12 versões mais recentes.
3. Inclua os dois arquivos no PR para `Developer` junto com as mudanças do launcher. Após os testes e a promoção para `main`, a publicação envia as notas para a release do instalador e para a aba **Launcher**.

### English

1. Set the new version in [`launcher-version.txt`](launcher-version.txt) using `MAJOR.MINOR.PATCH`, such as `1.1.10`.
2. Add an entry at the top of [`patch-notes/launcher.json`](patch-notes/launcher.json). Use the same number for `version`, the release date for `published` (`YYYY-MM-DD`), and matching entries in `portuguese` (Brazilian Portuguese) and `english`. Keep up to 12 of the most recent versions.
3. Include both files with the launcher changes in your PR to `Developer`. After testing and promoting to `main`, publishing sends the notes to the installer release and the **Launcher** tab.

```json
{
  "version": "1.1.10",
  "published": "2027-01-15",
  "portuguese": ["O progresso do download também mostra o tamanho total da atualização."],
  "english": ["Download progress now also shows the total update size."]
}
```
