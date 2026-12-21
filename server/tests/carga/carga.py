"""Teste de carga do link público (cenário de evento: QR code no telão).

Cada participante simulado abre a página /r/{slug} e, depois de "preencher" (alguns segundos), envia uma resposta
para /api/public/{slug}/responses. Os participantes chegam espalhados ao longo de --chegada segundos.

Uso:
  python carga.py --base http://localhost:5230 --slug evento --participantes 300 --chegada 60
  python carga.py ... --mesmo-ip        # todos saem pelo mesmo IP (Wi-Fi do evento)
  python carga.py ... --ips-distintos   # só no servidor LOCAL: cada participante com um X-Forwarded-For próprio

Sem dependências além da biblioteca padrão do Python. Nunca use --ips-distintos contra o site de verdade:
o servidor confia no último X-Forwarded-For (o do proxy do Render), então isso só faz sentido localmente.
"""
import argparse
import json
import random
import statistics
import threading
import time
import urllib.error
import urllib.request
import uuid
from concurrent.futures import ThreadPoolExecutor


def pedir(url, metodo="GET", corpo=None, cabecalhos=None, tempo_max=60):
    dados = json.dumps(corpo).encode() if corpo is not None else None
    req = urllib.request.Request(url, data=dados, method=metodo, headers=cabecalhos or {})
    if dados is not None:
        req.add_header("Content-Type", "application/json")
    t0 = time.perf_counter()
    try:
        with urllib.request.urlopen(req, timeout=tempo_max) as r:
            r.read()
            return r.status, time.perf_counter() - t0
    except urllib.error.HTTPError as e:
        e.read()
        return e.code, time.perf_counter() - t0
    except Exception:
        return 0, time.perf_counter() - t0  # sem resposta (tempo esgotado, conexão recusada…)


def percentil(v, p):
    if not v:
        return 0.0
    v = sorted(v)
    return v[min(len(v) - 1, int(round(p / 100 * (len(v) - 1))))]


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--base", required=True)
    ap.add_argument("--slug", required=True)
    ap.add_argument("--participantes", type=int, default=100)
    ap.add_argument("--chegada", type=float, default=60, help="segundos em que os participantes vão chegando")
    ap.add_argument("--preencher", type=float, nargs=2, default=(3.5, 8), help="tempo de preenchimento (mín máx), s")
    g = ap.add_mutually_exclusive_group()
    g.add_argument("--mesmo-ip", action="store_true")
    g.add_argument("--ips-distintos", action="store_true")
    a = ap.parse_args()

    base = a.base.rstrip("/")
    resultados = {"pagina": [], "envio": []}
    trava = threading.Lock()

    def participante(i):
        cab = {"User-Agent": "MilaCollect-teste-de-carga"}
        if a.ips_distintos:
            cab["X-Forwarded-For"] = f"10.{i // 65536 % 256}.{i // 256 % 256}.{i % 256 + 1}"
        elif a.mesmo_ip:
            cab["X-Forwarded-For"] = "10.99.99.99"
        time.sleep(random.uniform(0, a.chegada))
        st, t = pedir(f"{base}/r/{a.slug}", cabecalhos=cab)
        with trava:
            resultados["pagina"].append((st, t))
        preencher = random.uniform(*a.preencher)
        time.sleep(preencher)
        corpo = {
            "responseUid": str(uuid.uuid4()),
            "answers": {"nome": f"Participante {i}", "email": f"p{i}@exemplo.test", "nota": str(random.randint(3, 5)),
                        "pergunta": random.choice(["", "Como usar sem internet?", "Funciona no iPhone?", "Ótima palestra!"])},
            "website": "",
            "elapsedMs": int(preencher * 1000),
            "refused": False,
        }
        st, t = pedir(f"{base}/api/public/{a.slug}/responses", "POST", corpo, cab)
        with trava:
            resultados["envio"].append((st, t))

    inicio = time.perf_counter()
    with ThreadPoolExecutor(max_workers=a.participantes) as ex:
        list(ex.map(participante, range(a.participantes)))
    total = time.perf_counter() - inicio

    print(f"{a.participantes} participantes em {a.chegada:.0f} s (duração total {total:.0f} s)")
    for nome, r in resultados.items():
        codigos = {}
        for st, _ in r:
            codigos[st] = codigos.get(st, 0) + 1
        ok = [t for st, t in r if 200 <= st < 300]
        erros = len(r) - len(ok)
        print(f"  {nome:6}: {len(ok)}/{len(r)} ok ({100 * erros / max(1, len(r)):.1f}% erro)  "
              f"p50 {percentil(ok, 50):.2f}s  p95 {percentil(ok, 95):.2f}s  máx {max(ok, default=0):.2f}s  "
              f"códigos {dict(sorted(codigos.items()))}")
        if ok:
            _ = statistics.mean(ok)


if __name__ == "__main__":
    main()
