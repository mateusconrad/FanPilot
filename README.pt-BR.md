<p align="center">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="assets/brand/banner-dark.png">
    <img alt="FanPilot — temperaturas e fans da sua placa-mãe, no celular" src="assets/brand/banner-light.png" width="560">
  </picture>
</p>

<p align="center"><a href="README.md">English</a> · <b>Português</b></p>

<p align="center"><a href="https://fanpilot.macoxa.com.br/pt/"><b>fanpilot.macoxa.com.br</b></a>: downloads, telas e como foi feito</p>

# FanPilot

Monitor de temperatura e controle de fans pelo celular.

Painel web servido pelo próprio PC: temperaturas de CPU/placa-mãe/GPU, potência, clocks, gráficos dos últimos
10 minutos a 7 dias, curvas de fan da placa-mãe (editor de arrastar pontos, com ajuste fino de 1 em 1 e uso pelo
teclado e pelo leitor de tela) e fan da GPU. Acesso pela LAN só depois de parear o celular escaneando um QR code
exibido no PC. O painel fala português e inglês: segue o idioma do navegador e pode ser trocado no rodapé.

Como funciona por baixo: veja [docs/REVERSE_ENGINEERING.md](docs/REVERSE_ENGINEERING.md).

> **Aviso:** projeto independente, **sem relação com GIGABYTE, ASUS, NVIDIA** ou outros fabricantes, e não
> endossado por eles. "GIGABYTE", "Control Center", "EasyTune", "ASUS" e "NVIDIA" são marcas de seus respectivos
> donos. O FanPilot não distribui arquivos da Gigabyte: usa o GCC já instalado no seu PC. Ele altera o
> comportamento dos fans do seu hardware;
> **use por sua conta e risco** (veja as [proteções](#proteções-de-hardware)). Sem garantia, conforme a
> [licença](LICENSE).

## Requisitos

- Windows 10/11 64-bit (o .NET Framework 4.x necessário já vem no Windows).
- Ou Linux x64, em teste: veja [Linux](#linux-em-teste).
- Executar como **Administrador** (o `.exe` já pede elevação).
- Uma das duas formas de acesso à placa-mãe (o FanPilot escolhe sozinho):
  - **Placa Gigabyte com o Gigabyte Control Center** instalado e o serviço **EasyTune Engine Service** rodando.
    As curvas ficam gravadas no chip da placa. O FanPilot usa as DLLs do GCC já instalado, não as redistribui.
    Opcional: com o driver [PawnIO](https://pawnio.eu) instalado, o card da CPU mostra a temperatura dos núcleos
    (lida pelo LibreHardwareMonitor só na CPU, sem disputar o chip com o GCC); sem ele, mostra o sensor do socket.
  - **Qualquer outra placa (ASUS, MSI, ASRock… ou Gigabyte sem GCC)** via
    [LibreHardwareMonitor](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor), que precisa do driver
    **[PawnIO](https://pawnio.eu)**. Se ele faltar, o FanPilot oferece instalar na hora pelo `winget` (é só
    responder `S` na janela). Nessas placas o FanPilot executa as curvas (veja
    [Placas sem GCC](#placas-sem-gcc-curvas-executadas-pelo-fanpilot)). **Em teste.**
- GPU: NVIDIA pelo `nvml.dll` do driver; AMD, Intel Arc (e NVIDIA sem NVML) pelo LibreHardwareMonitor. Sem GPU
  dedicada, o resto funciona.

## Compilar e rodar

```powershell
.\build.ps1                     # .NET SDK 10; pacotes do NuGet fixados (com hash) pelo src\packages.lock.json
dotnet test                     # testes automatizados (sem hardware nem Administrador)
node --test "tests/js/*.test.mjs"  # testes do painel (Node 22+)
dotnet build src\FanPilot.csproj -c Debug; cd tests\e2e; npm ci; npx playwright test   # ponta a ponta, no Edge
.\bin\FanPilot.exe              # pede UAC, abre http://localhost:8787/pair; a janela mostra temperaturas e coolers
.\bin\FanPilot.exe --tui        # (sem UAC) a mesma tela, ligada a um FanPilot já rodando (o serviço)
.\bin\FanPilot.exe --log        # a janela mostra o log rolando, como antes
.\scripts\firewall.ps1          # (admin, uma vez) libera a porta 8787 no perfil de rede Privado
.\scripts\autostart.ps1         # (admin, opcional) sobe com o PC como serviço do Windows, sem janela, com o ícone na bandeja; um clique nele (ou menu Iniciar > FanPilot) abre a tela
.\scripts\package.ps1           # gera dist\FanPilot-<versão>-win-x64.zip para distribuir (sem data\)
.\scripts\package.ps1 -Installer   # e também dist\FanPilot-<versão>-win-x64-setup.exe (exige o Inno Setup 6)
.\bin\FanPilot.exe --version    # versão e commit, ex.: FanPilot 0.1.0+1a2b3c4
.\bin\FanPilot.exe --diagnose   # relatório só de leitura da placa (para placas ainda não testadas)
.\bin\FanPilot.exe --hardware-test [--fan N]   # (FanPilot fechado) roteiro de verificação na placa real, ~2 min
.\bin\FanPilot.exe --data <pasta>              # dados em outra pasta (padrão: data\ ao lado do exe)
.\bin\FanPilot.exe --service --data <pasta>    # modo serviço do Windows; o instalador o registra
.\bin\FanPilot.exe --import-data <pasta antiga> --data <pasta>   # (FanPilot fechado) traz curvas, pareamentos e nomes
```

Compilar exige o [.NET SDK 10](https://dotnet.microsoft.com/download/dotnet/10.0): o `global.json` fixa a versão, para
este PC e a CI compilarem igual (com outro SDK, o lock file e a versão do C# mudariam). Para **rodar**, basta o Windows: o
FanPilot usa o .NET Framework 4.7.2 que já vem nele.

O build não depende do Gigabyte Control Center: o FanPilot carrega as DLLs do GCC instalado só na hora de rodar, então
um mesmo build (ou zip) atende as placas Gigabyte e as outras.

O `--hardware-test` passa por velocidade fixa, uma curva vigiada pelo watchdog, Turbo, o fan da GPU e um "fechar e
abrir de novo", e grava `data\hwtest-<data>.md`. Ele só mexe no fan escolhido (e em todos no Turbo, a 100%), nunca
abaixo de 40%, recusa o fan da CPU e as bombas (pelo nome ou marcadas no painel), para se a CPU ou a GPU passarem
de 80 °C e devolve tudo como estava,
inclusive com Ctrl+C (fechar a janela no meio é a única saída que ele não intercepta). Código de saída: 0 passou,
6 falhou, 7 interrompido, 8 não executado.

Builds Debug aceitam `--fake-board`: o FanPilot inteiro roda com uma placa e uma GPU falsas, guardando os dados em
`data-fake\` (nunca no `data\` da placa real). `--fake-board=<cenário>` escolhe a placa: `demo` (o padrão, a B760M),
`worst` (8 fans, nomes longos, sensor desconectado), `unsupported` (sem controle de fans nem GPU), `down` (serviço da
placa fora do ar), `lhm` (curvas executadas pelo FanPilot) e `slow` (demora 4 s para abrir, como o GCC às vezes). A
placa falsa não precisa de Administrador: sem ele, o painel só abre em `localhost`. Para mexer só no visual, use o
`tools/ui-mock`.

Os testes de ponta a ponta (`tests/e2e`, Playwright) abrem o painel no Edge contra esse FanPilot, um cenário de cada
vez: dados, editor de curvas (arraste com as restrições, teclado, ajuste fino, foco e Esc, alvos de toque de 44 px,
predefinições, aplicar, restaurar), Turbo, GPU, reconexão do
painel quando o FanPilot reinicia, acessibilidade (axe-core) e screenshots em 320, 390 e 1024 px nos dois temas. Sem
Administrador, os testes que fazem o papel do celular na rede são pulados. A CI roda tudo como Administrador, mais o
smoke do zip da release (o exe do zip sobe, responde, `--version` e `--diagnose`), e guarda o relatório e os
screenshots como artefatos de cada execução.

No celular (mesma rede Wi-Fi): escaneie o QR da página `/pair`. O código vale ~3 min e é de uso único;
o aparelho fica pareado por 30 dias de inatividade. A página `/pair` (só acessível no próprio PC) lista e
despareia aparelhos.

**Modo painel** (`/panel` ou `/painel`, o link "Modo painel" no rodapé do painel): uma tela só de leitura, em tela
cheia, para um celular ou tablet velho ao lado do monitor ou uma telinha dentro do gabinete — as temperaturas de CPU e
GPU em letras grandes, potências, o uso da GPU, o RPM de cada fan e um minigráfico, com um layout para cada formato de
tela (inclusive as telas de gabinete de 800×480 e 1280×400). Nada nela mexe em fan. Os botões aparecem por alguns
segundos depois de um toque: tela cheia e "Manter a tela ligada" (a Wake Lock API quando o navegador oferece; senão,
um vídeo mudo em loop, que é o que funciona no HTTP sem criptografia da rede local). Para telas fixas:
`/painel?escala=1.3&tema=claro` (`tema=auto` segue o aparelho; o padrão é escuro). Em telas OLED, tudo se desloca alguns
pixels a cada 3 minutos.

## Linux (em teste)

O FanPilot também roda no Linux x64 (Ubuntu 24.04 e Fedora são a referência; qualquer distribuição com systemd e kernel
6.1 ou mais novo deve funcionar), e está **em teste** em placas de verdade
([#35](https://github.com/mateusconrad/FanPilot/issues/35)). Ele alcança a placa-mãe pelos drivers hwmon do kernel
(nct6775, it87, asus-ec-sensors…: o `sensors`, do lm-sensors, mostra se o kernel conhece o seu chip; se não conhecer,
o `sudo sensors-detect` diz qual módulo carregar) e a GPU pelo NVML (NVIDIA) ou pelo amdgpu (AMD). O FanPilot executa
as curvas, como nas placas sem o Gigabyte Control Center, que, como a bandeja e o instalador, fica no Windows. O pacote
leva o próprio .NET; do sistema, só precisa do ICU (`libicu`).

```bash
tar -xzf FanPilot-0.1.0-linux-x64.tar.gz && cd FanPilot-0.1.0-linux-x64
sudo ./FanPilot --diagnose          # relatório da placa, só leitura, para experimentar antes
sudo ./install.sh                   # instala em /opt/fanpilot como serviço do systemd, já rodando e no boot
/opt/fanpilot/FanPilot --tui        # a tela do terminal, ligada ao serviço (sem sudo)
sudo ./install.sh --remove          # remove; os dados ficam em /var/lib/fanpilot
```

O `install.sh --import-data <pasta>` traz curvas, pareamentos e nomes de uma pasta onde ele rodou antes; no fim, ele
mostra como abrir a porta no `ufw` ou no `firewalld` só para a rede de casa. O serviço devolve os fans à BIOS ao parar,
mesmo depois de um `kill -9` (`FanPilot --restore-fans`). Para gerar o pacote você mesmo, no Linux:
`sh scripts/package.sh` (basta o .NET SDK 10).

**Notebooks:** quando o kernel não oferece o controle do fan, o FanPilot o alcança pelo controlador embutido, só em
modelos com perfil medido no próprio hardware. Hoje, o **HP EliteBook 840 G3** ([detalhes](docs/NOTEBOOK-HP.md)). Ele
precisa do Secure Boot desativado (o kernel bloqueia o `/dev/port`) e do nbfc-linux parado; o painel não mostra o RPM.

## Versões e releases

- **Baixar:** cada versão sai na página [Releases](https://github.com/mateusconrad/FanPilot/releases) como
  `FanPilot-<versão>-win-x64-setup.exe` (o instalador) e `FanPilot-<versão>-win-x64.zip` (a versão portátil), com um
  `SHA256SUMS.txt` para conferir o download (`Get-FileHash .\FanPilot-0.1.0-win-x64.zip` deve dar o mesmo hash).
  Versões `0.x` saem como pre-release.
- **Instalador:** instala em `Program Files\FanPilot`, registra o serviço (sobe com o PC, antes do logon, e volta
  sozinho se fechar; dados em `%ProgramData%\FanPilot`), libera a porta no firewall só no perfil Privado, põe o ícone
  na bandeja a cada logon e "FanPilot" no menu Iniciar, oferece instalar o PawnIO (marcado só sem o Gigabyte Control
  Center) e, no fim, abre a página de pareamento. Instalar uma versão nova por cima para o serviço, troca os arquivos
  e o inicia de novo, com os dados mantidos. A desinstalação remove o serviço, a regra de firewall, a bandeja e o
  atalho, e pergunta se apaga os dados. Vindo da versão portátil: com o FanPilot fechado, num terminal como
  Administrador, `& "$env:ProgramFiles\FanPilot\FanPilot.exe" --import-data <pasta data antiga> --data
  "$env:ProgramData\FanPilot"` e `Restart-Service FanPilot` (o `autostart.ps1` fica para a versão portátil). Ainda
  sem assinatura digital (item 12): o Windows avisa ao abrir, como no zip.
- **Qual versão está rodando:** no rodapé do painel, na primeira linha do log, no `--diagnose` e em
  `FanPilot.exe --version` (num terminal como Administrador: o exe pede elevação e, fora dele, a janela fecha antes de
  dar para ler). O número vem do `Directory.Build.props` e o sufixo é o commit do build.
- **O que mudou:** [CHANGELOG.md](CHANGELOG.md).
- **CI:** cada push na `main` compila, roda os testes e guarda o zip como artefato da execução
  ([Actions](https://github.com/mateusconrad/FanPilot/actions)).
- **Lançar uma versão:** ajuste `VersionPrefix` no `Directory.Build.props`, troque `## [Não lançado]` no
  `CHANGELOG.md` por `## [<versão>] - <data>`, faça o commit e crie a tag: `git tag v0.1.0; git push origin v0.1.0`.
  O workflow `Release` confere que a tag bate com a versão, compila, testa e publica a release. Para ensaiar sem
  publicar nada: `gh workflow run release.yml` (os arquivos ficam como artefato da execução).

## Por que o Windows avisa ao abrir

O `FanPilot.exe` ainda não é assinado: a assinatura gratuita para projetos open source está sendo pedida ao
[SignPath Foundation](https://signpath.org). Um programa novo, sem editor verificável, que pede Administrador e fala
com o hardware é o perfil que o SmartScreen ("O Windows protegeu o computador") e alguns antivírus barram.

Para conferir que o zip é exatamente o publicado aqui (gerado pela CI a partir deste código, nunca num PC pessoal):

1. Baixe o zip e o `SHA256SUMS.txt` da mesma [release](https://github.com/mateusconrad/FanPilot/releases).
2. No PowerShell, na pasta do download:

   ```powershell
   (Get-FileHash .\FanPilot-0.1.0-win-x64.zip).Hash -eq (-split (Get-Content .\SHA256SUMS.txt))[0]
   ```

   `True` quer dizer que o arquivo é o da release. `False`: não use, baixe de novo.
3. Com o hash conferido, no aviso do SmartScreen: "Mais informações" › "Executar assim mesmo".

## Segurança

- Pareamento por QR: código aleatório de 144 bits, uso único, expira; tentativas erradas limitadas por IP.
- Sessão: cookie `HttpOnly; SameSite=Strict` com token de 256 bits; no disco só o SHA-256 (`bin\data\sessions.json`).
- `/pair` e `/api/pair/*` só respondem para `localhost`; requisições do próprio PC endereçadas a `localhost` ou
  `127.0.0.1` são consideradas confiáveis.
- Só são atendidas requisições endereçadas a este PC: o header `Host` precisa ser `localhost`, um IP das interfaces
  de rede, o nome do PC ou o `publicHost`, na porta configurada (o resto recebe `421`). Isso impede que uma página
  web alcance a API local por DNS rebinding. Para acessar por outro nome (ex.: o DNS do roteador), use `publicHost`.
- POSTs exigem o header `X-FanPilot` e `Origin` igual ao host (bloqueia CSRF). CSP restringe scripts a `'self'`.
- Tokens de integração (Prometheus, Home Assistant): 256 bits, criados só no PC, guardados como SHA-256; só leem o
  `/metrics` e o `/api/v1/sensors`.
- **Limitação:** é HTTP puro na LAN. Quem estiver na mesma rede e capturar o tráfego pode copiar o cookie.
  Use só em rede doméstica confiável (o script de firewall abre a porta apenas no perfil Privado).

## Compatibilidade

| Recurso | Gigabyte com GCC | Outras placas (LibreHardwareMonitor + PawnIO) |
|---|---|---|
| Monitoramento (temperaturas, RPM, tensões, clocks, potência) | Placas suportadas pelo GCC | Placas cujo chip de sensores o LibreHardwareMonitor reconhece (Nuvoton, ITE, Fintek…) |
| Controle de fans | Placas em que o GCC usa o caminho de "3ª geração" | Headers que o LibreHardwareMonitor consegue controlar |
| Onde a curva roda | No chip (continua sem o FanPilot) | No FanPilot (ao fechar, os fans voltam à BIOS) |
| Fan e sensores da GPU | NVIDIA (NVML); AMD e Intel Arc via LibreHardwareMonitor | Igual |

Testado em: **B760M GAMING X AX** (GCC 26.03.26.01). ASUS e outras placas: **em teste**, ainda sem placa
confirmada. A lista das placas relatadas está em [docs/COMPATIBILITY.md](docs/COMPATIBILITY.md). Se testar,
siga [docs/TESTANDO-OUTRAS-PLACAS.md](docs/TESTANDO-OUTRAS-PLACAS.md) e relate pelo
[formulário de compatibilidade](https://github.com/mateusconrad/FanPilot/issues/new?template=compatibilidade.yml):
o arquivo do `--diagnose` traz o link já preenchido e sai sem números de série nem UUIDs.

Para forçar um caminho, use `"backend"` no `config.json`: `"auto"` (padrão: GCC se instalado, senão
LibreHardwareMonitor), `"gigabyte"` ou `"lhm"`. Se uma atualização do GCC mudar a API interna que o FanPilot usa,
ele avisa no painel o que mudou e segue com o LibreHardwareMonitor (com `"gigabyte"`, ele para com a mensagem). O
`--diagnose` mostra a versão do GCC e se ela é compatível.

## Proteções de hardware

- **Gigabyte com GCC:** as curvas rodam **no chip ITE** — continuam valendo se o FanPilot fechar.
  Nas outras placas, veja [Placas sem GCC](#placas-sem-gcc-curvas-executadas-pelo-fanpilot).
- Toda curva: o mesmo número de pontos que a placa usa (8 na B760M), temperaturas crescentes, PWM nunca diminui com a temperatura, mínimo de 20%,
  100% obrigatório no último ponto (≤ 90 °C). O ponto 0 fica em 0 °C (o chip nunca desliga o fan).
- Modo "Fixo": velocidade constante, mas o chip ainda vai a 100% acima de 85 °C.
- "Restaurar original" volta à curva salva no primeiro uso (`bin\data\backup-curves.json`).
- Watchdog (15 s) reaplica sua curva se algo a sobrescrever (resume do sleep, GCC, BIOS).
  Se quiser voltar a usar o GCC para fans, clique em "Restaurar original" antes.
- **Turbo** (botão no card dos fans): coloca todos os fans da placa-mãe em 100% sem tocar no fan da GPU.
  Enquanto ligado, a edição individual fica bloqueada; ao desligar, cada fan volta exatamente ao que estava
  (curva/fixo do FanPilot ou curva original). O estado sobrevive a um reinício (`bin\data\global-mode.json`).
- **Perfis** (seletor no card dos fans): **Silencioso**, **Padrão** e **Performance** põem a curva da predefinição em
  todos os fans de uma vez (menos as bombas), no sensor de referência que cada um já usa; **Personalizado** devolve
  exatamente a sua configuração de antes. O Turbo funciona por cima de qualquer modo e, ao desligar, volta a ele.
  Editar um fan com um perfil ativo desliga o perfil: os outros fans ficam com a curva dele como configuração
  pessoal (o editor avisa antes). O modo sobrevive a um reinício (`bin\data\global-mode.json`, que substituiu o
  `turbo.json`).
- Fan da GPU em modo fixo volta sozinho para automático se a GPU chegar a 83 °C ou quando o FanPilot fecha.
- **Bomba do watercooler:** um header com "pump", "bomba" ou "AIO" no nome já aparece como bomba, e qualquer header
  pode ser marcado assim no editor ("Nome e função"). Com a proteção **Sempre 100%** (o padrão), qualquer
  configuração aplicada a ela vira 100%; com **Velocidade mínima**, nada fica abaixo do mínimo escolhido (50 a
  100%). Vale para o editor, o Turbo e a reaplicação das curvas salvas. "Restaurar original" continua permitido.
- **Nomes:** cada fan pode ter um nome seu (até 32 caracteres), que aparece no card e nos gráficos com o original ao
  lado. Nomes e funções ficam em `bin\data\fan-meta.json`, pela identidade do fan, e sobrevivem a reordenações.
- **Alertas:** o painel avisa, numa faixa no topo e no card "Alertas", quando um fan que girava para (lê menos de 100
  RPM por 5 s com pelo menos 30% comandado; bomba parada é crítico), quando a CPU passa de 95 °C ou a GPU de 87 °C
  por 10 s (limites ajustáveis; o alerta só termina 5 °C abaixo, depois de 30 s), quando a placa não responde por 1
  minuto e quando um fan foi devolvido à BIOS por segurança. Fans sem tacômetro nunca geram alerta.
  - **Fora do painel**, opcional: um tópico do [ntfy](https://ntfy.sh) (o botão "Gerar tópico" sugere um aleatório,
    difícil de adivinhar; assine o mesmo tópico no app do ntfy) ou um bot do Telegram (token e chat id). Cada alerta
    avisa no máximo uma vez a cada 10 min, e avisa de novo quando termina. Nada sai do PC sem um destino
    configurado, e as mensagens levam só o alerta e o nome do PC. O endereço do tópico e o token ficam cifrados com a
    DPAPI em `bin\data\alerts.json` (outro PC não consegue lê-los).
- **Histórico:** os gráficos mostram os últimos 10 minutos (ao vivo, uma leitura por segundo) ou, pelos arquivos que o
  FanPilot guarda, a última hora, as últimas 24 horas ou os últimos 7 dias, nos dois gráficos de uma vez (a escolha
  fica no aparelho). A cada 10 s, a média e o máximo de cada leitura (temperatura e potência da CPU e da GPU, RPM de
  cada fan) vão para `bin\data\history\<data>.csv`, cerca de 1 MB por dia; os dias além da retenção (`historyDays` no
  `config.json`: 7 por padrão, até 90; 0 desliga) são apagados. Um ponto dos gráficos longos junta várias linhas: a
  dica mostra a média e o máximo delas.

### Placas sem GCC: curvas executadas pelo FanPilot

O LibreHardwareMonitor só consegue fixar uma porcentagem num header ou devolvê-lo à BIOS; o chip não guarda a
curva. Por isso o FanPilot lê a temperatura e ajusta cada fan **uma vez por segundo**.

Para o fan não ficar subindo e descendo a cada pico de carga da CPU, cada curva tem uma **resposta** (no editor):
**Rápida**, **Equilibrada** (o padrão, também para as curvas salvas antes dela existir) ou **Suave**. Ela define
quanto a temperatura é suavizada antes de virar velocidade, quantos graus o PC precisa esfriar para o fan
desacelerar (1, 2 ou 4 °C) e a velocidade máxima de subida e de descida. O modo Fixo não é suavizado. As proteções
valem em qualquer resposta:

- **Último ponto da curva:** com a temperatura (sem suavização) no último ponto ou acima dele, o fan vai a 100% na
  hora.
- **Fans que você não alterou ficam com a BIOS** ("Controle da BIOS" no painel). "Devolver à BIOS" desfaz uma
  curva sua.
- **Ao fechar** (janela, Ctrl+C, logoff, desligar o PC) ou **se o FanPilot der erro fatal**, todos os fans voltam
  ao controle da BIOS.
- **Sensor de referência sem leitura** (ou com valor impossível, como 127 °C de uma entrada desconectada): aquele
  fan volta à BIOS até a leitura voltar.
- **Falhas seguidas** do LibreHardwareMonitor (5 em sequência): todos os fans voltam à BIOS.
- **A GPU como referência:** além dos sensores da placa, uma curva pode seguir a GPU, ou a maior entre a CPU e a GPU —
  aí os fans do gabinete aceleram quando um jogo esquenta a GPU com a CPU folgada. Sem leitura da GPU, "a maior entre"
  segue só o sensor, e "GPU" devolve o fan à BIOS até a leitura voltar.
- A velocidade é reaplicada a cada segundo, desfazendo o que a BIOS ou um app do fabricante tenha mudado.
- **Limite:** se o processo for **encerrado à força** (Gerenciador de Tarefas > Finalizar tarefa, `taskkill /f`)
  ou o PC travar, não há como reagir: o fan fica na última velocidade até a BIOS ou o FanPilot assumir de novo.
  Por isso o piso de 20% e o 100% obrigatório até 90 °C valem aqui também, e o serviço que o `autostart.ps1` instala
  é reiniciado pelo Windows 1 s depois de morrer.
- Não use junto com o controle de fans do fabricante (**ASUS Armoury Crate / AI Suite "Fan Xpert"**, MSI Center
  etc.): os dois vão disputar os fans. Desative o controle de fans de lá.

Limites ajustáveis em `bin\data\config.json` (`minDutyPercent`, `fixedModeSafetyTemp`, `maxFullSpeedTemp`,
`gpuSafetyTemp`, `port`, `publicHost`, `pairCodeTtlSeconds`, `sessionDays`, `backend`, `historyDays`).

## Operação

- **Parar:** feche a janela do FanPilot ou pressione Ctrl+C nela. Ao sair, o fan da GPU volta para automático.
  Na Gigabyte com GCC as curvas ficam gravadas no chip; nas outras placas os fans voltam ao controle da BIOS.
- **Uma instância por vez:** abrir o FanPilot com ele já rodando só abre o painel. Se outro programa estiver na
  porta, o FanPilot avisa e fecha antes de mexer em qualquer fan.
- **Idioma:** o painel segue o do navegador (português para qualquer `pt-*`, inglês para os outros) e pode ser
  trocado no rodapé; a escolha fica no aparelho. A janela do FanPilot, o `--diagnose` e o `--hardware-test` seguem o
  idioma do Windows. Os alertas enviados ao ntfy e ao Telegram saem no idioma do painel em que foram configurados.
- **Log:** `bin\data\fanpilot.log` (pareamentos, mudanças de fan, reaplicações do watchdog, erros), sempre em inglês,
  para uma mensagem ser encontrada numa busca em qualquer issue. Ao passar de 5 MB ele vira `fanpilot.1.log` (até 3
  arquivos antigos). Uma mensagem repetida em sequência aparece uma vez, com um resumo a cada minuto, e as falhas
  viram registros de mudança de estado (falhou, voltou).
- **Dados:** `bin\data\` guarda `config.json`, `sessions.json`, `backup-curves.json` (curvas originais, gravado
  só na primeira execução), `desired-curves.json` (curvas que o FanPilot mantém) e `machine.json` (identifica o PC
  e a placa-mãe). Cada arquivo é gravado de uma vez só (nunca fica pela metade) e guarda a versão anterior em
  `.bak`. Um arquivo ilegível é guardado como `<nome>.corrompido-<data>`, e o FanPilot segue com a versão anterior
  ou sem ele, avisando no painel. Um `config.json` inválido nunca é alterado: o FanPilot usa os valores padrão até
  ele ser corrigido. As curvas são guardadas pela identidade de cada fan, não pela posição: se uma atualização da
  BIOS ou do LibreHardwareMonitor mudar a ordem dos fans, cada curva continua no seu; a de um fan que sumiu não é
  aplicada a nenhum outro, e o painel oferece descartá-la. Versões do FanPilot anteriores a essa mudança não leem o
  formato novo; os arquivos antigos ficam como `.v1`.
- **Outro PC / troca de placa-mãe:** se `bin\data\` vier de outro PC ou de outra placa, o FanPilot não aplica as
  curvas, o backup nem os pareamentos antigos: eles são movidos para `bin\data\outra-maquina-<data>\` e tudo
  recomeça do zero (o `config.json` é mantido). Para levar o programa a outro PC, use o zip gerado por
  `scripts\package.ps1` (ou copie a pasta `bin\` sem a `data\`).
- **GCC e FanPilot juntos:** não use os dois para controlar fans ao mesmo tempo — um sobrescreve o outro, e o
  watchdog do FanPilot vai reaplicar a curva dele a cada 15 s. Para voltar ao GCC, use "Restaurar original" em
  cada fan alterado (isso também tira o fan do watchdog). Só monitorar com os dois abertos não tem problema.

## Integrações (Prometheus, Grafana, Home Assistant)

Só leitura: nada que uma integração faça muda um fan.

- **Token:** no PC, abra `http://localhost:8787/pair`, "Integrações": dê um nome e "Criar token". O token (`fp_…`)
  aparece uma vez só; o FanPilot guarda apenas o SHA-256 dele (`bin\data\integrations.json`), com quando foi criado e
  usado pela última vez. "Revogar" encerra na hora (a integração passa a receber `401`). A integração envia o token
  como `Authorization: Bearer fp_…` e alcança só o `/metrics` e o `/api/v1/sensors` (o resto recebe `403`). Pela
  rede, vale o mesmo que para o celular: a porta liberada no firewall e o endereço do PC (ou o `publicHost`).
- **Prometheus** (`/metrics`, no formato de texto): `fanpilot_up`, `fanpilot_info`, `fanpilot_cpu_temperature_celsius`,
  `fanpilot_cpu_power_watts`, `fanpilot_temperature_celsius{sensor,name}`, `fanpilot_power_watts{sensor,name}`,
  `fanpilot_fan_rpm{fan,name}`, `fanpilot_fan_duty_percent{fan,name}` (o que a curva do fan pede na temperatura atual;
  ausente enquanto a BIOS controla o fan), `fanpilot_gpu_temperature_celsius`, `fanpilot_gpu_power_watts`,
  `fanpilot_gpu_utilization_percent`, `fanpilot_gpu_fan_percent` e `fanpilot_alerts_active{severity}`.

  ```yaml
  scrape_configs:
    - job_name: fanpilot
      authorization:
        credentials: fp_…   # ou credentials_file: /etc/prometheus/fanpilot-token
      static_configs:
        - targets: ["192.168.0.10:8787"]   # o endereço do PC e a porta do FanPilot
  ```

- **Home Assistant pelo MQTT** (o jeito mais fácil): no painel, "Home Assistant (MQTT)": o endereço do broker (o do
  add-on Mosquitto, por exemplo), a porta (1883, ou 8883 com TLS), o usuário e a senha. As entidades aparecem sozinhas,
  num aparelho com o nome do PC: temperatura e potência da CPU e da GPU, uso e fan da GPU, RPM e velocidade pedida de
  cada fan, alertas ativos e um sensor de problema na placa-mãe, com os nomes no idioma do painel. O estado vai para
  `fanpilot/<pc>/state` a cada 5 s (o mesmo JSON do `/api/v1/sensors`), e `fanpilot/<pc>/availability` diz `online`
  ou `offline`, o que o broker também diz quando a conexão do FanPilot cai. Só leitura: o Home Assistant não
  controla nada. A senha fica cifrada com a DPAPI em `bin\data\mqtt.json`; com TLS, o Windows precisa confiar no
  certificado do broker.
- **Home Assistant** (sensor REST, `/api/v1/sensors`): um JSON que só ganha campos (`"version": 1`): `cpu`
  (`temperature`, `power`), `gpu` (`name`, `temperature`, `power`, `utilization`, `fan`; `null` sem GPU), `fans`
  (`id`, `name`, `label`, `pump`, `rpm`, `duty`), `temperatures` e `power` (`id`, `name`, `value`), `alerts` (`id`,
  `severity`, `title`), `board` (`name`, `backend`, `ok`), `time`, `fanpilot` (a versão) e `pc`.

  ```yaml
  # configuration.yaml; no secrets.yaml: fanpilot_auth: "Bearer fp_…"
  rest:
    - resource: http://192.168.0.10:8787/api/v1/sensors
      headers:
        Authorization: !secret fanpilot_auth
      scan_interval: 30
      sensor:
        - name: PC CPU
          value_template: "{{ value_json.cpu.temperature }}"
          unit_of_measurement: "°C"
          device_class: temperature
          state_class: measurement
        - name: PC fan System 1
          value_template: "{{ (value_json.fans | selectattr('name', 'eq', 'System 1') | first).rpm }}"
          unit_of_measurement: RPM
          state_class: measurement
  ```

## Problemas comuns

| Sintoma | Causa provável / solução |
|---|---|
| Celular não abre a página | Firewall: rode `scripts\firewall.ps1`. A regra vale só para rede **Privada** — se o Wi-Fi estiver como Pública, mude em Configurações › Rede › Propriedades. |
| QR aponta para IP errado | Escolha outro endereço na caixa da página `/pair` (ex.: o do Wi-Fi, não o `vEthernet`), ou fixe `publicHost` no `config.json`. |
| "Código inválido ou expirado" | O código é de uso único e dura ~3 min; escaneie o QR atual de novo. Muitas tentativas erradas bloqueiam o IP por 1 min. |
| Celular volta para a tela de bloqueio | Sessão revogada em `/pair`, cookies apagados ou 30 dias sem uso: pareie de novo. |
| Status "sensores da placa indisponíveis" | Gigabyte: `EasyTuneEngineService` parado (`services.msc`) ou GCC atualizado/removido. A GPU continua funcionando. |
| "Falta o driver PawnIO" | Placa sem GCC: feche e abra o FanPilot pela janela e responda `S` para instalar (ou instale pelo [site](https://pawnio.eu)). Rodando como serviço (`autostart.ps1`), ele não pergunta. |
| Placa sem GCC não mostra fans | O LibreHardwareMonitor não reconheceu ou não controla o chip dessa placa. Rode `FanPilot.exe --diagnose` e relate pelo link que vem no arquivo gerado. |
| FanPilot fecha logo ao abrir | Não está como Administrador, ou o GCC não está instalado. Veja o log. |
| "Esta placa-mãe não oferece controle de fans" | A placa não usa o caminho de controle que o FanPilot implementa; só o monitoramento funciona. |
| Fan da GPU não aceita modo fixo | Driver recusou o controle manual (mensagem com código NVML); o fan fica em automático. |
| Curva "volta sozinha" | Algo (GCC, BIOS, resume do sleep) a sobrescreveu; o watchdog reaplica em até 15 s e registra no log. |

## Exemplo: observações da placa de teste (B760M GAMING X AX)

- O GCC estava no modo global **FullSpeed** (`Control Center\Fan\setupmode.xml`): todas as curvas originais
  são 100% em qualquer temperatura. É isso que "Restaurar original" devolve.
- O header **CPU** marca 0 RPM e **System 3** também: nada com tacômetro está ligado neles. Não há
  controlador USB de watercooler (o único dispositivo USB de placa é o controlador RGB ITE da própria
  placa-mãe), então o AIO não reporta nada por software. Hipóteses: a bomba do watercooler está num header
  System (bombas costumam girar ~2000–2800 RPM constantes, como o **System 1** a ~2350) ou alimentada direto
  pela fonte (SATA/Molex), sem fio de RPM; os fans do radiador provavelmente estão no **System 2** (~1680 RPM,
  que usa o sensor CPU como referência). Confira fisicamente. **Se um header for a bomba, marque-o como bomba** no
  editor ("Nome e função"): bomba lenta reduz muito a refrigeração, e com a proteção "Sempre 100%" nada que o
  FanPilot aplique a deixa mais lenta. O gráfico de RPM omite headers que leem 0.
- Sensores de temperatura disponíveis para referência das curvas: System 1, PCH, CPU, PCIEX16, VRM MOS, System 2.
  A temperatura "CPU" do GCC é a do sensor da placa (socket), não a dos núcleos: o painel a chama de "CPU · socket" e,
  com o PawnIO instalado, mostra no card a temperatura dos núcleos ("CPU · pacote"). As curvas continuam no sensor da
  placa, porque é o que o chip lê.

## Ferramentas de engenharia reversa (`tools/`)

Programas de teste usados para validar a análise; precisam rodar como Administrador e referenciam as DLLs do GCC.
Não fazem parte do projeto: compile cada um com o `csc.exe` do .NET Framework, passando as DLLs do GCC em `/r:`.

| Arquivo | O que faz |
|---|---|
| `Probe.cs` | Primeira leitura via remoting: sensores do HardwareMonitor e tentativa nos módulos SmartGuardian. |
| `Probe2.cs` | Experimento que mostrou a falha da primeira chamada IPC (resolvida com retry) e os módulos "não suportados". |
| `Probe3.cs` | Leitura (somente) das curvas pelo caminho de 3ª geração (`SmartGuardianFanControlCoordinateSystemModule`). |
| `Probe4.cs` | Teste de escrita: aplica 40% no System 1 por 8 s, mede o RPM e **restaura a curva original** automaticamente. |
| `ui-mock/` | Servidor de dados falsos para mexer no painel **sem placa Gigabyte nem Administrador**: `python tools/ui-mock/mock.py` e abra `http://127.0.0.1:8799/__mock`. Alterna entre Demo, Pior caso (placa com 8 fans, nomes longos, sensores desconectados), Sem controle, Serviço fora e Turbo, em 320/390/1024 px e tema claro/escuro. |

## API

| Método | Rota | |
|---|---|---|
| GET | `/api/state` | snapshot atual (sensores, rpm, GPU) |
| GET | `/api/stream` | Server-Sent Events, 1 snapshot/s |
| GET | `/api/history?range=…` | `10m` (padrão): últimos 10 min, um ponto por segundo (temperaturas, potência, rpm). `1h`, `24h`, `7d`: dos arquivos em disco, no máximo 600 pontos, cada um com a média (`series`), o máximo (`max`) e o mínimo (`min`) das suas linhas de 10 s; `null` onde o FanPilot estava fechado |
| GET | `/api/fans` | curvas atuais, sensores de referência, limites |
| GET | `/api/info` | versão do FanPilot, backend e placa-mãe, e se o histórico em disco está ligado (`history`) |
| GET | `/metrics` | as leituras no formato de texto do Prometheus; também com um token de integração (veja Integrações) |
| GET | `/api/v1/sensors` | o JSON estável para integrações; também com um token de integração (veja Integrações) |
| GET/POST | `/api/mqtt` | Home Assistant pelo MQTT: `enabled`, `host`, `port`, `tls`, `username`, `password` (só quando enviada; `""` apaga), `discoveryPrefix`, e o `status` da conexão |
| GET | `/api/alerts` | alertas ativos e recentes (os ativos também vêm em cada snapshot, no campo `alerts`) |
| POST | `/api/alerts/ack` | `{"id":"…"}` tira o alerta da faixa (ele continua na lista enquanto durar) |
| GET/POST | `/api/alerts/settings` | limites, nome do PC e destinos; os segredos voltam só mascarados; `""` remove um destino |
| POST | `/api/alerts/test` | envia uma mensagem de teste para os destinos configurados |
| POST | `/api/fans/{i}` | `{"mode":"fixed","percent":40}` ou `{"mode":"curve","style":"SmartFanMode","points":[[0,30],…N pontos em %, N = pointCount do fan],"tempInput":2}`; onde o FanPilot executa as curvas, também `"response"` (`fast`, `balanced`, `smooth`) e `"source"` (`sensor`, `gpu` ou `max`, a maior entre o `tempInput` e a GPU) |
| POST | `/api/fans/{i}/restore` | volta à curva original |
| POST | `/api/fans/{i}/meta` | `{"label":"Frente","role":"pump","pumpPolicy":"min","pumpMinPercent":70}` nome (até 32 caracteres; vazio volta ao original) e função; `role` `fan` ou `pump`, `pumpPolicy` `full` (sempre 100%) ou `min` (piso de 50 a 100%) |
| POST | `/api/fans/turbo` | `{"on":true}` todos os fans da placa-mãe em 100%; `{"on":false}` devolve cada fan ao estado anterior |
| POST | `/api/fans/mode` | `{"mode":"profile:quiet"}` (ou `profile:standard`, `profile:performance`) põe o perfil em todos os fans menos as bombas; `{"mode":"custom"}` devolve a configuração pessoal |
| POST | `/api/gpu/fan` | `{"mode":"auto"}` ou `{"mode":"fixed","percent":50}` |

Os erros vêm como `{"error": "<texto em inglês>", "code": "err.curve.points", "params": {"n": 8}}`; avisos, alertas e
mensagens da placa, como `{"code", "params", "text"}`. O painel traduz pelo código (`wwwroot/i18n/`).

## Estrutura

```
src/        C# (.NET Framework 4.7.2, FanPilot.csproj): IBoard + pontes Gigabyte (GCC) e LibreHardwareMonitor,
            NVML, servidor HTTP/SSE, auth, política de fans, --diagnose
tests/      testes automatizados: xUnit (dotnet test), painel (tests/js, node --test) e ponta a ponta (tests/e2e, Playwright)
wwwroot/    painel (index.html/app.js), pareamento (pair.html/pair.js), dicionários em português e inglês (i18n/),
            qrcode-generator (MIT)
tools/      probes usados na engenharia reversa
assets/     identidade visual: SVGs-fonte, ícone do .exe, banners (regenerar: python assets/brand/build.py)
scripts/    firewall, auto-início, empacotamento da release, notas da release e checagem de encoding
.github/    CI, release por tag e Dependabot
docs/       relatório da engenharia reversa, guia para testar outras placas (nos dois idiomas), placas testadas,
            roadmap e specs
```

## Licença

[MIT](LICENSE). Componentes de terceiros: [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md).
