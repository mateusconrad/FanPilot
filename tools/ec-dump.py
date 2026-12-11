#!/usr/bin/env python3
"""Etapa 0 da spec 31: amostra os 256 registradores do EC, sem alterar nenhum.

Uso: sudo python3 tools/ec-dump.py <rótulo> [segundos]

O único comando enviado ao EC é o de leitura (0x80). O resultado vai para
~/fanpilot-ec/<rótulo>.json.
"""
import glob
import json
import os
import sys
import time

DADOS, COMANDO = 0x62, 0x66
OBF, IBF = 0x01, 0x02
LER = 0x80
OBSERVADOS = (0x22, 0x26, 0x2E, 0x2F)


class Ec:
    def __init__(self, fd):
        self.fd = fd
        self.falhas = 0

    def _porta(self, porta):
        return os.pread(self.fd, 1, porta)[0]

    def _envia(self, porta, valor):
        os.pwrite(self.fd, bytes([valor]), porta)

    def _espera(self, flag, ligado, limite=0.05):
        fim = time.monotonic() + limite
        while bool(self._porta(COMANDO) & flag) != ligado:
            if time.monotonic() > fim:
                raise TimeoutError
            time.sleep(0.00002)

    def ler(self, registrador, tentativas=5):
        for _ in range(tentativas):
            try:
                self._espera(IBF, False)
                self._envia(COMANDO, LER)
                self._espera(IBF, False)
                self._envia(DADOS, registrador)
                self._espera(OBF, True)
                return self._porta(DADOS)
            except TimeoutError:
                self.falhas += 1
                time.sleep(0.01)
        return None


def texto(caminho):
    try:
        with open(caminho) as f:
            return f.read().strip()
    except OSError:
        return None


def sensores():
    leituras = {"cpu": None, "pwm1_enable": None}
    for h in glob.glob("/sys/class/hwmon/hwmon*"):
        nome = texto(h + "/name")
        if nome == "coretemp" and (t := texto(h + "/temp1_input")):
            leituras["cpu"] = int(t) / 1000
        elif nome == "hp":
            leituras["pwm1_enable"] = texto(h + "/pwm1_enable")
    return leituras


def mostra(valor):
    return "--" if valor is None else f"{valor:3d}"


def main():
    if len(sys.argv) < 2 or os.geteuid() != 0:
        sys.exit(__doc__)
    rotulo = os.path.basename(sys.argv[1])
    duracao = int(sys.argv[2]) if len(sys.argv) > 2 else 60

    ec = Ec(os.open("/dev/port", os.O_RDWR))
    amostras = []
    inicio = time.monotonic()
    print("  t    CPU   " + "  ".join(f"0x{r:02X}" for r in OBSERVADOS))
    try:
        while time.monotonic() - inicio < duracao:
            amostra = {"t": round(time.monotonic() - inicio, 1), **sensores()}
            regs = amostra["ec"] = [ec.ler(r) for r in range(256)]
            amostras.append(amostra)
            print(f"{amostra['t']:5.1f}  {amostra['cpu']}  " + "   ".join(mostra(regs[r]) for r in OBSERVADOS))
            time.sleep(2)
    except KeyboardInterrupt:
        pass

    usuario = os.environ.get("SUDO_USER", "root")
    pasta = os.path.join(os.path.expanduser("~" + usuario), "fanpilot-ec")
    os.makedirs(pasta, exist_ok=True)
    arquivo = os.path.join(pasta, rotulo + ".json")
    with open(arquivo, "w") as f:
        json.dump({"modelo": texto("/sys/class/dmi/id/product_name"),
                   "bios": texto("/sys/class/dmi/id/bios_version"),
                   "falhas": ec.falhas, "amostras": amostras}, f)
    for caminho in (pasta, arquivo):
        os.chown(caminho, int(os.environ.get("SUDO_UID", 0)), int(os.environ.get("SUDO_GID", 0)))
    print(f"\n{len(amostras)} amostras, {ec.falhas} falhas de leitura. Salvo em {arquivo}")


if __name__ == "__main__":
    main()
