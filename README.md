# The Last Teacher Launcher

Launcher Windows x64 de The Last Teacher. Para instalar, use a versão mais recente nas [releases do launcher](https://github.com/Caetas123/launcher-the-last-teacher/releases/latest). O projeto Unity e os arquivos baixados pelo launcher são publicados em [game-the-last-teacher](https://github.com/Caetas123/game-the-last-teacher).

## Desenvolvimento

- Execute `dotnet run --project Tests -c Release` para testar instalação, atualizações incrementais e reparo.
- Execute `pwsh -File scripts/build-installer.ps1` com o SDK .NET 10 e o Inno Setup 6 para gerar o instalador.
- Para regenerar a cena de combate da interface, execute `python scripts/make_combat.py CAMINHO_DO_REPOSITORIO_DO_JOGO` com Pillow.

`Desktop` contém a interface Windows. `Core` verifica o manifesto assinado do jogo e instala somente os blocos que faltam. `ReleaseTool` mantém o empacotamento e a verificação usados pela publicação do jogo. A chave de assinatura fica no repositório do jogo.

## Publicação

Abra os PRs em `Developer` e promova para `main` depois que os testes passarem. Um push em `main` gera o instalador em um runner hospedado e publica o executável, as notas do launcher e o SHA-256. Para uma nova versão, atualize `launcher-version.txt` e adicione uma entrada bilíngue no início de `patch-notes/launcher.json`, mantendo até 12 entradas no catálogo.

As notas do jogo vêm do manifesto da release do jogo. As notas do launcher vêm da própria release do instalador, com as notas embarcadas disponíveis quando a consulta falhar. Ao instalar uma versão nova por cima da anterior, são preservados os dados do jogador e a pasta do jogo.
