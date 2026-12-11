# Notebook HP EliteBook 840 G3: o fan pelo controlador embutido (Linux)

Medido em 08/12/2026: i5-6300U, BIOS N75 01.58, Fedora 45 (kernel 7.3), Secure Boot desativado, com a opção "Fan
Always on while on AC Power" da BIOS ligada na maior parte dos testes. O desenho está na
[spec 31](specs/31-notebooks-linux.md).

**No notebook:** velocidade fixa, curva, Turbo, devolução à BIOS, Ctrl+C, `kill -9` seguido de `--restore-fans`, volta
da suspensão e `--hardware-test`. **Limite:** o painel mostra 0 RPM, porque o controlador não informa a rotação.

## O que o kernel oferece

Nada que sirva. O `hp-wmi` cria só o `pwm1_enable`, que neste modelo recusa a escrita de `0` e de `2` ("argumento
inválido"). Não há `pwm1` nem `fan1_input`, e o Fedora compila o kernel sem o `ec_sys`.

## Registradores

Pelo protocolo ACPI do controlador (portas `0x62`/`0x66`, em `/dev/port`):

| Registrador | Uso |
|---|---|
| `0x2F` | velocidade pedida, escala invertida: 40 = máxima, 164 = lenta |
| `0x2E` | velocidade atual na mesma escala (não é RPM) |
| `0x2F` = `255` | devolve o fan ao firmware, que volta a escrever o próprio valor |

- O fan leva cerca de 4 s para responder, e o valor escrito só aparece na leitura depois disso.
- Um valor escrito fica até o `255`. **Escrever de volta o valor anterior não devolve o fan:** ele ficou parado com a
  CPU a 76 °C.
- O firmware usa de 54 (CPU a 79 °C) a 164.

O FanPilot trata a porcentagem como linear em 1/valor, supondo que o registrador seja um período. Isso não foi medido
com tacômetro; a escala nunca resfria menos do que uma linear no próprio registrador.

## Risco conhecido: disputa com o kernel

O driver ACPI do kernel usa as mesmas portas `0x62`/`0x66` (bateria, temperatura, teclas), e o lock dele não é acessível
de fora. Se uma transação dele se intercalar com uma do FanPilot, ela pode falhar, ou um byte de uma pode parar na outra:
um valor no registrador errado, com o efeito descrito no fim desta página. O FanPilot só escreve quando a velocidade
muda e confere depois, o que reduz a exposição, mas não a elimina. Usar o `ec_sys` do kernel, que serializa os acessos,
fica para depois; o Fedora não o compila.

## Outro modelo

Um modelo novo é uma entrada em `EcProfile.All` (`src/HwmonEc.cs`), só depois de medida nele:

1. `sudo python3 tools/ec-dump.py repouso 60` e `sudo python3 tools/ec-dump.py carga 120` (só leitura): quais
   registradores acompanham a temperatura. Os perfis do [nbfc-linux](https://github.com/nbfc-linux/nbfc-linux) dizem
   onde procurar.
2. Escrita acompanhada, de preferência olhando o fan. O `tools/ec-test.py` é o roteiro usado no 840 G3 e só roda
   nele: para outro modelo, ajuste os registradores e valores a partir do passo 1.
3. Comprovar a devolução: depois dela, o valor tem de voltar a mudar com a temperatura.

Escrever num registrador errado do controlador pode travar o notebook ou mexer em carga e energia.
