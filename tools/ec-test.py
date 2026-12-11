#!/usr/bin/env python3
"""Etapa 0 da spec 31: ESCREVE no EC do EliteBook 840 G3, com devolução no fim.

Uso: sudo python3 tools/ec-test.py

Escreve só o 0x2F: máxima, lenta, máxima, e então 255 para tentar devolver o
controle ao firmware. Se o firmware não retomar (ou a CPU chegar a 70 °C), o
fan fica na máxima até reiniciar. O registro vai para ~/fanpilot-ec/teste.json.
"""
import importlib.util
import json
import os
import signal
import sys
import time

_spec = importlib.util.spec_from_file_location("ec_dump", os.path.join(os.path.dirname(__file__), "ec-dump.py"))
dump = importlib.util.module_from_spec(_spec)
sys.dont_write_bytecode = True
_spec.loader.exec_module(dump)

ESCREVER = 0x81
MODELO = "HP EliteBook 840 G3"
LIMITE = 70.0
MAXIMA, DEVOLVER = 40, 255
FASES = (  # (descrição, valor de 0x2F, segundos)
    ("MÁXIMA (40)", MAXIMA, 15),
    ("LENTA (164)", 164, 15),
    ("MÁXIMA de novo (40)", MAXIMA, 15),
)


class Ec(dump.Ec):
    def escrever(self, registrador, valor, tentativas=5):
        for _ in range(tentativas):
            try:
                self._espera(dump.IBF, False)
                self._envia(dump.COMANDO, ESCREVER)
                self._espera(dump.IBF, False)
                self._envia(dump.DADOS, registrador)
                self._espera(dump.IBF, False)
                self._envia(dump.DADOS, valor)
                self._espera(dump.IBF, False)
                return
            except TimeoutError:
                self.falhas += 1
                time.sleep(0.01)
        raise OSError(f"EC não aceitou a escrita em 0x{registrador:02X}")


def observar(ec, fase, segundos, registro):
    print(f"\n== {fase}")
    for _ in range(segundos):
        s = dump.sensores()
        regs = {f"0x{r:02X}": ec.ler(r) for r in dump.OBSERVADOS}
        registro.append({"fase": fase, **s, **regs})
        print(f"  CPU {s['cpu']}  " + "  ".join(f"{k}={dump.mostra(v)}" for k, v in regs.items()))
        if (s["cpu"] is None or s["cpu"] >= LIMITE):
            raise RuntimeError(f"CPU em {s['cpu']} °C (limite {LIMITE})")
        time.sleep(1)


def testar(ec, registro):
    temperatura = dump.sensores()["cpu"]
    if temperatura is None or temperatura >= LIMITE - 5:
        sys.exit(f"CPU em {temperatura} °C: espere esfriar abaixo de {LIMITE - 5}. Nada foi escrito.")
    devolvido = False
    try:
        for fase, valor, segundos in FASES:
            ec.escrever(0x2F, valor)
            observar(ec, fase, segundos, registro)
        ec.escrever(0x2F, DEVOLVER)
        observar(ec, "DEVOLVENDO (255)", 20, registro)
        devolvido = ec.ler(0x2F) not in (None, DEVOLVER, MAXIMA)
    except (RuntimeError, OSError, KeyboardInterrupt) as erro:
        print(f"\nInterrompido: {erro or 'Ctrl+C'}")
    finally:
        if devolvido:
            print("\nO firmware retomou o controle do fan.")
        else:
            try:
                ec.escrever(0x2F, MAXIMA)
                print("\nDevolução não confirmada: fan deixado na MÁXIMA. Reinicie para devolvê-lo ao firmware.")
            except OSError as erro:
                print(f"\nNÃO foi possível escrever no EC ({erro}): o estado do fan é DESCONHECIDO. Reinicie agora.")


def main():
    if os.geteuid() != 0:
        sys.exit(__doc__)
    if dump.texto("/sys/class/dmi/id/product_name") != MODELO:
        sys.exit(f"Este teste é só para o {MODELO}.")
    for sinal in (signal.SIGTERM, signal.SIGHUP):
        signal.signal(sinal, signal.default_int_handler)

    ec = Ec(os.open("/dev/port", os.O_RDWR))
    registro = []
    try:
        testar(ec, registro)
    finally:
        if registro:
            pasta = os.path.join(os.path.expanduser("~" + os.environ.get("SUDO_USER", "root")), "fanpilot-ec")
            os.makedirs(pasta, exist_ok=True)
            arquivo = os.path.join(pasta, "teste.json")
            with open(arquivo, "w") as f:
                json.dump({"falhas": ec.falhas, "registro": registro}, f)
                f.flush()
                os.fsync(f.fileno())  # um desligamento logo em seguida não perde o registro
            for caminho in (pasta, arquivo):
                os.chown(caminho, int(os.environ.get("SUDO_UID", 0)), int(os.environ.get("SUDO_GID", 0)))


if __name__ == "__main__":
    main()
