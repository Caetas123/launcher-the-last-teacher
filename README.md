# The Last Teacher Launcher

Launcher Windows x64 e instalador do jogo. A interface fica em Desktop, a instalação e a verificação de integridade em Core e o empacotamento em ReleaseTool. Os frames de fundo usam os sprites e a arena do próprio jogo. Para regenerá-los, rode python launcher/scripts/make_combat.py com Pillow.

## Build local

Instale o SDK .NET 10, Inno Setup 6 e o Unity da versão indicada em ProjectSettings/ProjectVersion.txt. A partir da raiz do repositório:

- Testes do updater com dotnet run --project launcher/Tests -c Release.
- Instalador com pwsh -File launcher/scripts/build-installer.ps1. A opção -Compiler aceita o caminho de ISCC.exe.
- Build pública do jogo com Unity em batch mode, target StandaloneWindows64 e método LauncherWindowsBuild.Build. Defina TLT_UNITY_OUTPUT para uma pasta de saída vazia e passe -projectPath com a raiz do jogo.

O instalador cria os atalhos opcionais **The Last Teacher Launcher** e **Jogar The Last Teacher**. O segundo usa --direct. A instalação do jogo e seu destino são independentes do executável do launcher. A desinstalação preserva o jogo baixado e os dados do jogador. Ao mudar o destino no launcher, a cópia anterior é preservada para recuperação.

## Atualizações públicas

Cada push em `main` executa o workflow **Windows launcher** em runners hospedados pelo GitHub. O workflow testa a instalação, gera o instalador e publica uma release estável no GitHub. Se os arquivos em `Assets`, `Packages` ou `ProjectSettings` mudarem desde a release anterior, o GitHub Actions compila o jogo no Unity. Nos demais pushes, o publicador reconstrói o jogo com os blocos do manifesto assinado e confere a integridade dos arquivos antes de gerar a nova release.

Cadastre `UNITY_EMAIL` e `UNITY_PASSWORD` em **Settings → Secrets and variables → Actions**. Para Unity Personal, cadastre também `UNITY_LICENSE` com o arquivo `.ulf`. Para Unity Pro, cadastre `UNITY_SERIAL`. O segredo `TLT_RELEASE_PRIVATE_KEY` deve corresponder à chave pública incorporada no launcher. Os jobs de compilação Unity e de publicação são acionados apenas por pushes em `main`. Os pull requests para `Developer` e `main` executam os testes do launcher e a montagem do instalador. [Ativação no GameCI](https://game.ci/docs/github/activation/)

O cliente consulta a última release estável por HTTPS, verifica o manifesto assinado e baixa blocos Brotli ausentes ou alterados. Uma geração só fica ativa depois de todos os arquivos passarem em SHA-256. O reparo usa o manifesto da versão instalada.

O instalador e o aplicativo leem a versão de launcher/launcher-version.txt. Atualize essa versão e acrescente uma entrada bilíngue a launcher/patch-notes/launcher.json para publicar alterações do launcher. Para notas editoriais do jogo, edite launcher/patch-notes/current.json no push que inclui a mudança, usando listas pt-BR e en. O publicador usa o bundleVersion do Unity como referência e incrementa o patch quando o conteúdo do jogo muda sem aumento explícito da versão. Um push que muda apenas o launcher mantém a versão do jogo. Preserve as tags estáveis. Para reverter conteúdo, publique um novo push com a correção.

O assistente oferece instalação por usuário. A janela, os atalhos e a atualização funcionam sem ferramentas de desenvolvimento no PC do jogador. A distribuição do executável sem Authenticode pode exibir o alerta de editor desconhecido do Windows. A assinatura do manifesto do jogo é independente da assinatura Authenticode do instalador.
