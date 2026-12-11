# Fan de notebook no Linux (controlador embutido)

- **Item:** 31 (proposta)
- **Tipo:** funcionalidade, segurança
- **Esforço:** M
- **Depende de:** 27, 28b

## Problema

Em muitos notebooks o kernel não expõe `pwmN`: o fan é do controlador embutido (EC). No HP EliteBook 840 G3, o
`hp-wmi` só tem `pwm1_enable` (automático ou máximo), sem `pwm1` nem `fan1_input`. O `HwmonBoard` exige `pwmN` e
`pwmN_enable`, então mostra as temperaturas e nenhum fan controlável.

## Objetivo

Controlar por curva o fan de notebooks conhecidos no Linux, começando pelo EliteBook 840 G3, de forma que um novo
modelo entre como um perfil (dados), sem código novo.

Fora do escopo: notebooks sem perfil, detecção automática de registradores e o caminho Windows para estes modelos.

## Medido no 840 G3 (08/12/2026, BIOS N75 01.58)

| Registrador | Uso |
|---|---|
| `0x2F` | velocidade pedida, escala invertida: 40 = máxima, 164 = lenta |
| `0x2E` | velocidade atual na mesma escala (não é RPM) |
| `0x2F` = `255` | devolve o fan ao firmware, que volta a escrever o próprio valor em cerca de 6 s |

- Só o `0x2F` é escrito. `0x22` e `0x26`, usados no perfil nbfc do 850 G3, não são necessários.
- Confirmado olhando o fan com a tampa aberta. O efeito leva cerca de 4 s para aparecer.
- Um valor escrito fica até o `255`: **repor o valor anterior não devolve o controle** (o fan ficou parado em 69 com a
  CPU a 76 °C).
- O firmware usou 69 (CPU a 45 °C), 58 (58 °C) e 54 (79 °C); com "Fan Always on while on AC Power", também 164.
- O `pwm1_enable` do `hp-wmi` recusa `0` e `2` (argumento inválido) neste modelo.
- Depois do `255`, o `0x2F` volta a variar com a temperatura (69 → 61 a 58 °C).

O nbfc-linux é GPL-3.0 e o FanPilot é MIT: usar só os números medidos no hardware, sem copiar código nem os arquivos
de perfil.

## Solução

1. **Saída de fan comum.** `IFanOutput` sai de `LhmBoard.cs` para um arquivo compilado nos dois alvos, e o
   `HwmonBoard` passa a usá-la: `PwmOutput` (o `pwmN` de hoje, aninhada em `HwmonBoard`) e `EcFanOutput`. As curvas continuam no
   `SoftwareCurveEngine`.
2. **Acesso ao EC** (`HwmonEc.cs`, atrás de uma interface `IEc` para os testes): protocolo ACPI pelas portas
   `0x62`/`0x66` em `/dev/port`, com espera dos flags, timeout e repetição. O driver ACPI do kernel usa as mesmas
   portas, então uma leitura pode falhar por disputa. Não dá para contar com o `ec_sys`: o Fedora compila sem ele.
   Com Secure Boot (kernel lockdown) o `/dev/port` é bloqueado: o painel avisa e nada é escrito.
3. **Perfis** (`EcProfile.All`, em `src/HwmonEc.cs`): nome DMI exato do produto, registradores, mínimo, máximo e valor de devolução.
   840 G3: `0x2F`/`0x2E`, 164, 40 e 255. Sem correspondência exata, o EC não é tocado. A porcentagem é linear em
   1/valor (o registrador parece um período, hipótese não medida); isso nunca resfria menos que a escala linear.
4. O fan aparece como "Notebook fan", chave `ec/<perfil>`, como no Uniwill.

## Segurança

- Só escreve em modelo com perfil confirmado em hardware.
- A curva nunca desliga o fan: 0% é a velocidade mínima do perfil.
- Temperatura de CPU no limite crítico do perfil (85 °C no 840 G3): 100% na hora.
- Sensor sem leitura, falhas repetidas, saída e Ctrl+C devolvem ao firmware, como nos headers de hoje.
- `kill -9`: o arquivo de restauração em `/run/fanpilot/` guarda também o perfil do fan do EC, e o `--restore-fans`
  o devolve (só no modelo do perfil). Se a devolução falhar, tenta deixar o fan na máxima, mantém a entrada
  no arquivo e tenta de novo a cada segundo.
- O `0x2F` é escrito quando o valor muda; 8 s depois da última escrita, também se a leitura divergir (volta da
  suspensão), porque a leitura atrasa em relação à escrita. Duas conferências
  divergentes seguidas: devolve ao firmware, para de escrever e avisa no painel.
- nbfc-linux rodando junto: aviso no painel e o FanPilot não assume o fan.

## Etapas

Feitas: 0 a 4, e validadas no 840 G3 (08/12/2026).

0. **Confirmar os registradores no 840 G3** (ponto de parada). Dump do EC só de leitura em repouso e sob carga; depois,
   escrita acompanhada de poucos valores, de ouvido, com a temperatura na tela e abaixo de 70 °C. Se não responder,
   parar aqui e rever.
1. Refatorar `IFanOutput` sem mudar comportamento; testes atuais passam.
2. `IEc`, perfil do 840 G3 e `EcFanOutput`, com testes contra um EC falso.
3. Restauração, `--diagnose` (modelo DMI, perfil, acesso ao `/dev/port`, só leitura) e `--hardware-test` sem RPM.
4. Textos nos dois dicionários, README, `CHANGELOG.md`, `COMPATIBILITY.md` e `docs/NOTEBOOK-HP.md`.

## Critérios de aceite

- [x] No 840 G3, a curva muda o fan de forma perceptível.
- [x] "BIOS" no painel, Ctrl+C e `kill -9` seguido de `--restore-fans` devolvem o fan ao firmware.
- [x] Depois de suspender e voltar, a curva é reaplicada em até 10 s.
- [x] Num modelo sem perfil, nenhuma escrita no EC (teste automatizado).

## Testes

- Automatizados, com EC falso: conversão da escala, escrita e devolução, restauração pelo arquivo, temperatura crítica,
  falhas repetidas, modelo sem perfil.
- Manuais, no 840 G3: os critérios de aceite e o `--hardware-test`.
