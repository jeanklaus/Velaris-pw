"""Publicador do cliente Velaris 1.7.6.

O estado da publicação (chave privada, cache, último manifesto, histórico, saída) fica na pasta do publicar.ini,
FORA deste repositório. Veja publicar.ini.exemplo.

Comandos:
  python publicar.py chaves   --ini X\\publicar.ini     gera a chave de assinatura (UMA vez) e launcher\\ChavePublica.cs
  python publicar.py          --ini X\\publicar.ini     só prepara: varre o cliente, mostra o que mudou, gera saida\\
  python publicar.py --enviar --ini X\\publicar.ini     prepara e envia por SFTP (pergunta antes; --sim pula a pergunta)
  python publicar.py --destino-local PASTA --ini ...    grava numa pasta local que imita o servidor (testes)

Opções: --versao 2026.12.20-1   --completo (recalcula todos os hashes, ignora o cache)

Fluxo:
  1. varre a pasta do cliente ignorando [excluir]; [inicial] marca arquivos que o próprio jogo regrava (o launcher só
     os cria se faltarem, nunca os sobrescreve); [substituir] troca/acrescenta arquivos (o Velaris.exe compilado,
     o serverlist de produção) sem gravar nada dentro do cliente
  2. confere [conferir] (ex.: o ELEMENTCLIENT.EXE e os .data têm de ser os da versão aprovada)
  3. SHA-256 (cache em cache_hashes.json para não reler 32 GB toda vez)
  4. compara com ultimo_manifest.txt e lista o que mudou
  5. gera saida\\manifest.txt + manifest.txt.sig (RSA-SHA256) + versao.txt (+ noticias.txt)
  6. --enviar: sobe os arquivos alterados (.parte + rename), depois o manifesto por último. Retomável.
"""
import argparse
import base64
import configparser
import datetime as dt
import hashlib
import json
import os
import re
import shutil
import sys
import time
from pathlib import Path

for _s in (sys.stdout, sys.stderr):
    try:
        _s.reconfigure(encoding="utf-8", errors="replace")
    except Exception:
        pass

AQUI = Path(__file__).resolve().parent
CHAVE_PUBLICA_CS = AQUI.parent / "launcher" / "ChavePublica.cs"
INI_PADRAO = os.environ.get("VELARIS_PUBLICAR_INI", r"C:\Velaris176\publicar\publicar.ini")
INI = BASE = CHAVE_PRIVADA = CACHE = ULTIMO = HISTORICO = SAIDA = NOTICIAS = None


def configurar_caminhos(ini):
    global INI, BASE, CHAVE_PRIVADA, CACHE, ULTIMO, HISTORICO, SAIDA, NOTICIAS
    INI = Path(ini).resolve()
    BASE = INI.parent
    CHAVE_PRIVADA = BASE / "chave_privada.pem"
    CACHE = BASE / "cache_hashes.json"
    ULTIMO = BASE / "ultimo_manifest.txt"
    HISTORICO = BASE / "historico"
    SAIDA = BASE / "saida"
    NOTICIAS = BASE / "noticias.txt"


def ler_ini():
    global CACHE, CHAVE_PRIVADA
    cfg = configparser.ConfigParser(interpolation=None)
    cfg.optionxform = str
    if not INI.exists():
        sys.exit(f"falta {INI} (copie publicar.ini.exemplo)")
    cfg.read(INI, encoding="utf-8-sig")
    # um ini de teste pode reaproveitar o cache de hashes e a chave do ini real
    if cfg.has_option("estado", "cache"):
        CACHE = Path(cfg.get("estado", "cache"))
    if cfg.has_option("estado", "chave_privada"):
        CHAVE_PRIVADA = Path(cfg.get("estado", "chave_privada"))
    return cfg


def lista(cfg, secao, chave):
    if not cfg.has_option(secao, chave):
        return []
    return [l.strip() for l in cfg.get(secao, chave).splitlines() if l.strip() and not l.strip().startswith(";")]


def padrao_para_regex(p):
    p = p.replace("\\", "/").lower()
    r = re.escape(p).replace(r"\*\*", "\0").replace(r"\*", "[^/]*").replace(r"\?", "[^/]").replace("\0", ".*")
    return re.compile("^" + r + "$"), ("/" in p)


class Filtro:
    def __init__(self, excluir):
        self.exc = [padrao_para_regex(p) for p in excluir]

    def excluido(self, rel):
        l = rel.lower()
        nome = l.rsplit("/", 1)[-1]
        return any(rx.match(l if com_barra else nome) for rx, com_barra in self.exc)


def sha256_arquivo(caminho, tamanho, mostrar=None):
    h = hashlib.sha256()
    lidos = 0
    with open(caminho, "rb") as f:
        for bloco in iter(lambda: f.read(1 << 20), b""):
            h.update(bloco)
            lidos += len(bloco)
            if mostrar:
                mostrar(lidos, tamanho)
    return h.hexdigest()


def fmt(b):
    for u in ("B", "KB", "MB", "GB"):
        if b < 1024 or u == "GB":
            return f"{b:.1f} {u}" if u != "B" else f"{int(b)} B"
        b /= 1024


def analisar_manifesto(texto):
    arquivos, remover, versao = {}, [], ""
    for l in texto.replace("\r\n", "\n").split("\n"):
        if not l or l[0] == "#":
            continue
        c = l.split("\t")
        if c[0] == "versao":
            versao = c[1]
        elif c[0] in ("arquivo", "inicial"):
            arquivos[c[3]] = (c[1], int(c[2]))
        elif c[0] == "remover":
            remover.append(c[1])
    return versao, arquivos, remover


# ---------------------------------------------------------------- chaves

def cmd_chaves():
    from cryptography.hazmat.primitives import serialization
    from cryptography.hazmat.primitives.asymmetric import rsa
    BASE.mkdir(parents=True, exist_ok=True)
    if CHAVE_PRIVADA.exists():
        print(f"{CHAVE_PRIVADA} já existe; não vou sobrescrever (trocar a chave invalida todos os launchers já distribuídos).")
        key = serialization.load_pem_private_key(CHAVE_PRIVADA.read_bytes(), password=None)
    else:
        key = rsa.generate_private_key(public_exponent=65537, key_size=3072)
        CHAVE_PRIVADA.write_bytes(key.private_bytes(serialization.Encoding.PEM, serialization.PrivateFormat.PKCS8, serialization.NoEncryption()))
        print(f"chave privada gerada: {CHAVE_PRIVADA}  (GUARDE, FAÇA BACKUP E NUNCA PUBLIQUE)")
    pub = key.public_key().public_numbers()
    n = pub.n.to_bytes((pub.n.bit_length() + 7) // 8, "big")
    e = pub.e.to_bytes((pub.e.bit_length() + 7) // 8, "big")
    xml = f"<RSAKeyValue><Modulus>{base64.b64encode(n).decode()}</Modulus><Exponent>{base64.b64encode(e).decode()}</Exponent></RSAKeyValue>"
    CHAVE_PUBLICA_CS.write_text(
        "// Gerado por publicar\\publicar.py chaves. Chave pública que valida a assinatura do manifest.txt.\n"
        "// A chave privada correspondente NÃO fica neste repositório.\n"
        "namespace Velaris\n{\n    static class ChavePublica\n    {\n"
        f"        public const string Xml = \"{xml}\";\n"
        "    }\n}\n", encoding="utf-8")
    print(f"chave pública gravada em {CHAVE_PUBLICA_CS}")


def assinar(dados):
    from cryptography.hazmat.primitives import hashes, serialization
    from cryptography.hazmat.primitives.asymmetric import padding
    if not CHAVE_PRIVADA.exists():
        sys.exit("falta a chave privada; rode: publicar.py chaves")
    key = serialization.load_pem_private_key(CHAVE_PRIVADA.read_bytes(), password=None)
    sig = key.sign(dados, padding.PKCS1v15(), hashes.SHA256())
    key.public_key().verify(sig, dados, padding.PKCS1v15(), hashes.SHA256())   # confere antes de publicar
    return base64.b64encode(sig).decode()


# ---------------------------------------------------------------- preparar

def preparar(args, cfg):
    raiz = Path(cfg.get("cliente", "raiz"))
    if not (raiz / "element" / "ELEMENTCLIENT.EXE").exists():
        sys.exit(f"não achei element\\ELEMENTCLIENT.EXE em {raiz}")

    # 1. varredura + substituições
    filtro = Filtro(lista(cfg, "excluir", "padroes"))
    so_inicial = Filtro(lista(cfg, "inicial", "padroes"))
    origem = {}        # caminho publicado -> arquivo local
    for dirpath, _dirs, files in os.walk(raiz):
        for nome in files:
            p = Path(dirpath) / nome
            rel = p.relative_to(raiz).as_posix()
            if not filtro.excluido(rel) or so_inicial.excluido(rel):   # [inicial] vence [excluir]
                origem[rel] = p
    if cfg.has_section("substituir"):
        for rel, local in cfg.items("substituir"):
            rel = rel.replace("\\", "/").strip("/")
            local = Path(local.strip())
            if not local.is_file():
                sys.exit(f"[substituir] {rel}: arquivo {local} não existe")
            origem[rel] = local
            print(f"substituição: {rel} <- {local}")
    arquivos = {}
    for rel, p in origem.items():
        st = p.stat()
        arquivos[rel] = (st.st_size, st.st_mtime_ns)
    total = sum(t for t, _ in arquivos.values())
    print(f"cliente: {len(arquivos)} arquivos, {fmt(total)} (após exclusões e substituições)")

    # 2. hashes (cache por caminho local + tamanho + data)
    cache = json.loads(CACHE.read_text(encoding="utf-8")) if CACHE.exists() and not args.completo else {}
    hashes = {}
    inicio = time.time()
    novos = 0
    for i, rel in enumerate(sorted(arquivos)):
        tam, mtime = arquivos[rel]
        chave = str(origem[rel])
        c = cache.get(chave)
        if c and c[0] == tam and c[1] == mtime:
            hashes[rel] = c[2]
            continue
        ultimo_pct = [-1]

        def mostrar(lidos, t, rel=rel, i=i):
            pct = lidos * 100 // max(t, 1)
            if pct != ultimo_pct[0] and pct % 10 == 0:
                ultimo_pct[0] = pct
                print(f"  hash {i + 1}/{len(arquivos)} {rel[:60]:<60} {pct:3d}%", flush=True)
        hashes[rel] = sha256_arquivo(origem[rel], tam, mostrar if tam > 500 << 20 else None)
        cache[chave] = [tam, mtime, hashes[rel]]
        novos += 1
        if novos % 2000 == 0:
            CACHE.write_text(json.dumps(cache, ensure_ascii=False), encoding="utf-8")
            print(f"  {i + 1}/{len(arquivos)} arquivos, {time.time() - inicio:.0f} s", flush=True)
    CACHE.write_text(json.dumps(cache, ensure_ascii=False), encoding="utf-8")
    print(f"hashes prontos em {time.time() - inicio:.0f} s ({novos} calculados)")

    # 3. conferências obrigatórias
    if cfg.has_section("conferir"):
        for rel, esperado in cfg.items("conferir"):
            rel = rel.replace("\\", "/")
            if rel not in hashes:
                sys.exit(f"CONFERÊNCIA FALHOU: {rel} não está no pacote")
            if hashes[rel].lower() != esperado.strip().lower():
                sys.exit(f"CONFERÊNCIA FALHOU: {rel} tem hash {hashes[rel]}, esperado {esperado}. Nada foi publicado.")
        print("conferências OK")

    # 4. comparação com a última publicação
    versao_ant, ant_arquivos, ant_remover = ("", {}, [])
    if ULTIMO.exists():
        versao_ant, ant_arquivos, ant_remover = analisar_manifesto(ULTIMO.read_text(encoding="utf-8"))
    alterados = sorted(rel for rel in arquivos if rel not in ant_arquivos or ant_arquivos[rel][0] != hashes[rel])
    remover = sorted((set(ant_remover) | (set(ant_arquivos) - set(arquivos))) - set(arquivos))

    hoje = dt.date.today().strftime("%Y.%m.%d")
    if args.versao:
        versao = args.versao
    elif versao_ant.startswith(hoje + "-"):
        versao = f"{hoje}-{int(versao_ant.rsplit('-', 1)[1]) + 1}"
    else:
        versao = hoje + "-1"

    # 5. manifesto + assinatura
    linhas = ["# velaris manifest 1", f"versao\t{versao}", f"gerado\t{dt.datetime.now().isoformat(timespec='seconds')}"]
    for rel in sorted(arquivos):
        tipo = "inicial" if so_inicial.excluido(rel) else "arquivo"
        linhas.append(f"{tipo}\t{hashes[rel]}\t{arquivos[rel][0]}\t{rel}")
    for rel in remover:
        linhas.append(f"remover\t{rel}")
    if len(linhas) - 3 - len(remover) != len(arquivos):
        sys.exit("ERRO INTERNO: o manifesto não lista todos os arquivos. Nada foi publicado.")
    manifesto = ("\n".join(linhas) + "\n").encode("utf-8")

    if SAIDA.exists():
        shutil.rmtree(SAIDA)
    SAIDA.mkdir()
    (SAIDA / "manifest.txt").write_bytes(manifesto)
    (SAIDA / "manifest.txt.sig").write_text(assinar(manifesto) + "\n", encoding="ascii")
    (SAIDA / "versao.txt").write_text(versao + "\n", encoding="utf-8")
    if NOTICIAS.exists():
        shutil.copy2(NOTICIAS, SAIDA / "noticias.txt")
    (SAIDA / "arquivos_alterados.txt").write_text("\n".join(alterados) + "\n", encoding="utf-8")

    bytes_alt = sum(arquivos[r][0] for r in alterados)
    print(f"\nversão {versao}  (anterior: {versao_ant or 'nenhuma'})")
    print(f"alterados/novos: {len(alterados)} arquivos, {fmt(bytes_alt)}")
    for r in alterados[:40]:
        print(f"   + {r}  ({fmt(arquivos[r][0])})")
    if len(alterados) > 40:
        print(f"   ... e mais {len(alterados) - 40} (lista completa em saida\\arquivos_alterados.txt)")
    if remover:
        print(f"remover nos jogadores: {len(remover)}")
        for r in remover[:20]:
            print(f"   - {r}")
    print(f"manifesto em {SAIDA}")
    return origem, versao, arquivos, hashes, alterados, remover


# ---------------------------------------------------------------- envio

def registrar_publicado(versao):
    HISTORICO.mkdir(exist_ok=True)
    shutil.copy2(SAIDA / "manifest.txt", HISTORICO / f"{versao}.manifest.txt")
    shutil.copy2(SAIDA / "manifest.txt", ULTIMO)
    print(f"publicação registrada: versão {versao}")


def enviar_local(destino, origem, alterados, remover):
    destino = Path(destino)
    (destino / "files").mkdir(parents=True, exist_ok=True)
    for rel in alterados:
        d = destino / "files" / rel
        d.parent.mkdir(parents=True, exist_ok=True)
        if d.exists():
            d.unlink()
        try:
            os.link(origem[rel], d)          # mesmo disco: hardlink, sem gastar espaço
        except OSError:
            shutil.copy2(origem[rel], d)
    for rel in remover:
        d = destino / "files" / rel
        if d.exists():
            d.unlink()
    for n in ("versao.txt", "noticias.txt", "manifest.txt.sig", "manifest.txt"):
        if (SAIDA / n).exists():
            shutil.copy2(SAIDA / n, destino / n)
    print(f"gravado em {destino} ({len(alterados)} arquivos)")


def enviar_sftp(cfg, origem, versao, arquivos, hashes, alterados, remover):
    import paramiko

    host = cfg.get("servidor", "host")
    porta = cfg.getint("servidor", "porta", fallback=22)
    usuario = cfg.get("servidor", "usuario")
    chave = cfg.get("servidor", "chave", fallback="").strip() or None
    remoto = cfg.get("servidor", "pasta_remota").rstrip("/")

    progresso_arq = BASE / f"enviados_{versao}.json"
    enviados = json.loads(progresso_arq.read_text()) if progresso_arq.exists() else {}
    pendentes = [r for r in alterados if enviados.get(r) != hashes[r]]
    print(f"\nconectando em {usuario}@{host}:{porta} ... ({len(pendentes)} arquivos a enviar)")

    cli = paramiko.SSHClient()
    hosts = BASE / "known_hosts"
    if not hosts.exists():
        sys.exit(f"falta {hosts}: copie a linha do host do known_hosts de confiança (não aceito chave de servidor desconhecida)")
    cli.load_host_keys(str(hosts))
    cli.set_missing_host_key_policy(paramiko.RejectPolicy())
    cli.connect(host, porta, usuario, key_filename=chave, timeout=20, allow_agent=False, look_for_keys=False)
    sftp = cli.open_sftp()

    def mkdir_p(caminho):
        atual = ""
        for p in caminho.strip("/").split("/"):
            atual += "/" + p
            try:
                sftp.stat(atual)
            except IOError:
                sftp.mkdir(atual)

    def tam_remoto(caminho):
        try:
            return sftp.stat(caminho).st_size
        except IOError:
            return -1

    mkdir_p(remoto + "/files")
    total = sum(arquivos[r][0] for r in pendentes)
    feito = 0
    inicio = time.time()
    ultimo_print = 0.0
    for i, rel in enumerate(pendentes):
        local = origem[rel]
        tam = arquivos[rel][0]
        alvo = f"{remoto}/files/{rel}"
        parte = alvo + ".parte"
        mkdir_p(alvo.rsplit("/", 1)[0])
        ja = tam_remoto(parte)
        if ja > tam:
            sftp.remove(parte)
            ja = 0
        ja = max(ja, 0)
        with open(local, "rb") as f, sftp.open(parte, "ab" if ja > 0 else "wb") as rf:
            rf.set_pipelined(True)
            f.seek(ja)
            enviado = ja
            while True:
                bloco = f.read(1 << 18)
                if not bloco:
                    break
                rf.write(bloco)
                enviado += len(bloco)
                agora = time.time()
                if agora - ultimo_print >= 15:
                    ultimo_print = agora
                    feito_agora = feito + enviado
                    print(f"  [{i + 1}/{len(pendentes)}] {fmt(feito_agora)}/{fmt(total)}  {fmt(feito_agora / max(agora - inicio, 0.1))}/s  {rel[:60]}", flush=True)
        if tam_remoto(parte) != tam:
            sys.exit(f"\ntamanho remoto diferente em {rel}; rode de novo para retomar")
        if tam_remoto(alvo) >= 0:
            sftp.remove(alvo)
        sftp.rename(parte, alvo)
        feito += tam
        enviados[rel] = hashes[rel]
        if i % 200 == 0 or tam > 50 << 20:
            progresso_arq.write_text(json.dumps(enviados))
    progresso_arq.write_text(json.dumps(enviados))
    print(f"arquivos enviados: {len(pendentes)}, {fmt(total)} em {time.time() - inicio:.0f} s")

    for rel in remover:
        try:
            sftp.remove(f"{remoto}/files/{rel}")
            print(f"  removido no servidor: {rel}")
        except IOError:
            pass

    # manifesto por último, com troca atômica (rename do sftp sobrescreve no OpenSSH com posix-rename)
    for n in ("versao.txt", "noticias.txt", "manifest.txt.sig", "manifest.txt"):
        if (SAIDA / n).exists():
            sftp.put(str(SAIDA / n), f"{remoto}/{n}.novo")
    for n in ("versao.txt", "noticias.txt", "manifest.txt.sig", "manifest.txt"):
        if (SAIDA / n).exists():
            sftp.posix_rename(f"{remoto}/{n}.novo", f"{remoto}/{n}")
    sftp.close()
    cli.close()
    progresso_arq.unlink(missing_ok=True)
    print(f"manifesto ativado no servidor: versão {versao}")


# ---------------------------------------------------------------- main

def main():
    ap = argparse.ArgumentParser(description="Publicador do cliente Velaris 1.7.6")
    ap.add_argument("comando", nargs="?", default="preparar", choices=["preparar", "chaves"])
    ap.add_argument("--versao")
    ap.add_argument("--enviar", action="store_true")
    ap.add_argument("--sim", action="store_true", help="não pergunta antes de enviar")
    ap.add_argument("--completo", action="store_true", help="recalcula todos os hashes")
    ap.add_argument("--destino-local", help="pasta local que imita o servidor (testes)")
    ap.add_argument("--ini", default=INI_PADRAO, help=f"configuração (padrão: {INI_PADRAO})")
    args = ap.parse_args()
    configurar_caminhos(args.ini)

    if args.comando == "chaves":
        cmd_chaves()
        return

    cfg = ler_ini()
    origem, versao, arquivos, hashes, alterados, remover = preparar(args, cfg)

    if args.destino_local:
        enviar_local(args.destino_local, origem, alterados, remover)
        registrar_publicado(versao)
        return
    if not args.enviar:
        print("\nnada enviado (use --enviar para publicar na VPS).")
        return
    if not alterados and not remover:
        print("\nnada mudou desde a última publicação; nada a enviar.")
        return
    if not args.sim:
        resp = input(f"\nEnviar a versão {versao} para {cfg.get('servidor', 'host')}? (s/n) ").strip().lower()
        if resp != "s":
            print("cancelado.")
            return
    enviar_sftp(cfg, origem, versao, arquivos, hashes, alterados, remover)
    registrar_publicado(versao)


if __name__ == "__main__":
    main()
