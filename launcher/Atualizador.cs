using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Velaris
{
    /// <summary>Estado lido pela janela a cada poucos milissegundos (escrito por várias threads).</summary>
    public class EstadoProgresso
    {
        long feitos, total;
        int arquivosFeitos, arquivosTotal;
        volatile string fase = "", detalhe = "";
        readonly MedidorVelocidade medidor = new MedidorVelocidade();

        public string Fase { get { return fase; } }
        public string Detalhe { get { return detalhe; } set { detalhe = value ?? ""; } }
        public long BytesFeitos { get { return Interlocked.Read(ref feitos); } }
        public long BytesTotal { get { return Interlocked.Read(ref total); } }
        public int ArquivosFeitos { get { return Volatile.Read(ref arquivosFeitos); } }
        public int ArquivosTotal { get { return Volatile.Read(ref arquivosTotal); } }
        public double Fracao { get { long t = BytesTotal; return t <= 0 ? 0 : Math.Min(1.0, (double)BytesFeitos / t); } }
        public double BytesPorSegundo { get { return medidor.BytesPorSegundo; } }

        public void Iniciar(string fase, long totalBytes, int totalArquivos)
        {
            this.fase = fase; detalhe = "";
            Interlocked.Exchange(ref feitos, 0); Interlocked.Exchange(ref total, totalBytes);
            Volatile.Write(ref arquivosFeitos, 0); Volatile.Write(ref arquivosTotal, totalArquivos);
            medidor.Zerar();
        }
        public void Somar(long bytes, bool rede) { Interlocked.Add(ref feitos, bytes); if (rede && bytes > 0) medidor.Registrar(bytes); }
        public void Definir(long bytes) { Interlocked.Exchange(ref feitos, bytes); }
        public void ArquivoConcluido() { Interlocked.Increment(ref arquivosFeitos); }
    }

    public class ResultadoAtualizacao
    {
        public string Versao;
        public int ArquivosBaixados;
        public long BytesBaixados;
        public int ArquivosRemovidos;
    }

    /// <summary>
    /// Compara a pasta do jogo com o manifesto publicado e baixa só o que mudou, vários arquivos ao mesmo tempo.
    /// Servidor: &lt;UrlBase&gt;manifest.txt, manifest.txt.sig, versao.txt, noticias.txt, files/&lt;caminho&gt;
    /// </summary>
    public class Atualizador
    {
        public readonly string Raiz;
        public readonly string UrlBase;
        public const int Paralelos = 6;

        readonly HttpClient http;
        readonly Action<string> log;
        readonly string arquivoCache;
        // caminho -> [tamanho, mtimeTicks, sha256]; evita reler 32 GB de hash a cada abertura
        readonly Dictionary<string, string[]> cache = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase);
        readonly object travaCache = new object();
        readonly Stopwatch relogioCache = Stopwatch.StartNew();
        bool cacheSujo;

        const int TamanhoBloco = 1 << 20;
        static readonly TimeSpan TempoSemDados = TimeSpan.FromSeconds(60);

        public Atualizador(string raiz, string urlBase, Action<string> log)
        {
            Raiz = raiz;
            UrlBase = urlBase.EndsWith("/") ? urlBase : urlBase + "/";
            this.log = log;
            var handler = new HttpClientHandler { AutomaticDecompression = DecompressionMethods.None, UseProxy = true };
            http = new HttpClient(handler);
            http.Timeout = TimeSpan.FromHours(12); // o controle real é TempoSemDados
            http.DefaultRequestHeaders.UserAgent.ParseAdd("VelarisLauncher/" + JanelaPrincipal.VersaoLauncher);
            http.DefaultRequestHeaders.CacheControl = new CacheControlHeaderValue { NoCache = true };
            arquivoCache = Path.Combine(raiz, "velaris_cache.txt");
            CarregarCache();
        }

        // ---------- manifesto ----------

        public async Task<Manifesto> ObterManifestoAsync(CancellationToken ct)
        {
            byte[] dados = await BaixarBytesAsync("manifest.txt", TimeSpan.FromSeconds(30), ct);
            byte[] assinatura;
            try
            {
                var sigTexto = Encoding.ASCII.GetString(await BaixarBytesAsync("manifest.txt.sig", TimeSpan.FromSeconds(20), ct)).Trim();
                assinatura = Convert.FromBase64String(sigTexto);
            }
            catch (Exception ex)
            {
                throw new ErroAssinatura("assinatura do manifesto não encontrada (" + ex.Message + ")");
            }
            if (!AssinaturaValida(dados, assinatura))
                throw new ErroAssinatura("a assinatura do manifesto não confere; atualização recusada por segurança");

            var m = Manifesto.Analisar(Encoding.UTF8.GetString(dados));
            log("Manifesto versão " + m.Versao + ": " + m.Arquivos.Count + " arquivos, " + m.Remover.Count + " remoções.");
            return m;
        }

        public async Task<string> BaixarTextoAsync(string nome, CancellationToken ct)
        {
            var b = await BaixarBytesAsync(nome, TimeSpan.FromSeconds(15), ct);
            return Encoding.UTF8.GetString(b).TrimStart('﻿');
        }

        static bool AssinaturaValida(byte[] dados, byte[] assinatura)
        {
            using (var rsa = new RSACryptoServiceProvider())
            {
                rsa.FromXmlString(ChavePublica.Xml);
                return rsa.VerifyData(dados, CryptoConfig.MapNameToOID("SHA256"), assinatura);
            }
        }

        // ---------- verificação ----------

        public string CaminhoLocal(string relativo)
        {
            return Path.Combine(Raiz, relativo.Replace('/', Path.DirectorySeparatorChar));
        }

        /// <summary>Lista o que está faltando ou diferente. Roda em thread de fundo.</summary>
        public List<EntradaArquivo> VerificarArquivos(Manifesto m, bool ignorarCache, string ignorar, EstadoProgresso est, CancellationToken ct)
        {
            est.Iniciar("Verificando", m.TamanhoTotal, m.Arquivos.Count);
            var pendentes = new List<EntradaArquivo>();
            long feito = 0;

            foreach (var e in m.Arquivos)
            {
                ct.ThrowIfCancellationRequested();
                if (ignorar != null && string.Equals(e.Caminho, ignorar, StringComparison.OrdinalIgnoreCase)) { feito += e.Tamanho; est.Definir(feito); continue; }
                var fi = new FileInfo(CaminhoLocal(e.Caminho));
                if (e.SoInicial && fi.Exists) { feito += e.Tamanho; est.Definir(feito); est.ArquivoConcluido(); continue; }
                if (!fi.Exists || fi.Length != e.Tamanho)
                {
                    pendentes.Add(e);
                    feito += e.Tamanho; est.Definir(feito); est.ArquivoConcluido();
                    continue;
                }

                string sha = null;
                string[] c;
                lock (travaCache)
                    if (!ignorarCache && cache.TryGetValue(e.Caminho, out c)
                        && c[0] == fi.Length.ToString(CultureInfo.InvariantCulture)
                        && c[1] == fi.LastWriteTimeUtc.Ticks.ToString(CultureInfo.InvariantCulture))
                        sha = c[2];

                if (sha == null)
                {
                    est.Detalhe = e.Caminho;
                    long base0 = feito;
                    sha = Sha256Arquivo(fi.FullName, lidos => est.Definir(base0 + lidos), ct);
                    GuardarNoCache(e.Caminho, fi.FullName, sha);
                }

                if (!string.Equals(sha, e.Sha256, StringComparison.OrdinalIgnoreCase))
                    pendentes.Add(e);
                feito += e.Tamanho; est.Definir(feito); est.ArquivoConcluido();
            }
            SalvarCache(true);
            est.Detalhe = "";
            log("Verificação: " + pendentes.Count + " de " + m.Arquivos.Count + " arquivos precisam ser baixados.");
            return pendentes;
        }

        /// <summary>Bytes que ainda faltam baixar (desconta o que já está em .velaris_baixando).</summary>
        public long BytesAFazer(List<EntradaArquivo> pendentes)
        {
            long t = 0;
            foreach (var e in pendentes)
            {
                var tmp = CaminhoLocal(e.Caminho) + ".velaris_baixando";
                long ja = File.Exists(tmp) ? new FileInfo(tmp).Length : 0;
                t += Math.Max(0, e.Tamanho - (ja <= e.Tamanho ? ja : 0));
            }
            return t;
        }

        // ---------- download ----------

        public async Task BaixarPendentesAsync(List<EntradaArquivo> pendentes, EstadoProgresso est, CancellationToken ct, ResultadoAtualizacao r)
        {
            long total = 0;
            foreach (var e in pendentes) total += e.Tamanho;
            est.Iniciar("Baixando", total, pendentes.Count);

            // os grandes primeiro: não sobra um arquivo de 4 GB baixando sozinho no fim
            var fila = new ConcurrentQueue<EntradaArquivo>(pendentes.OrderByDescending(e => e.Tamanho));
            Exception erro = null;
            using (var cts = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                var trabalhadores = Enumerable.Range(0, Paralelos).Select(_ => Task.Run(async () =>
                {
                    EntradaArquivo e;
                    while (!cts.IsCancellationRequested && fila.TryDequeue(out e))
                    {
                        try
                        {
                            await BaixarComTentativasAsync(e, est, cts.Token);
                            lock (r) { r.ArquivosBaixados++; r.BytesBaixados += e.Tamanho; }
                            est.ArquivoConcluido();
                        }
                        catch (Exception ex)
                        {
                            if (!(ex is OperationCanceledException)) Interlocked.CompareExchange(ref erro, ex, null);
                            cts.Cancel();
                        }
                    }
                })).ToArray();
                await Task.WhenAll(trabalhadores);
            }
            SalvarCache(true);
            if (erro != null) throw erro;
            ct.ThrowIfCancellationRequested();
            est.Definir(total);
        }

        async Task BaixarComTentativasAsync(EntradaArquivo e, EstadoProgresso est, CancellationToken ct)
        {
            var contado = new long[1]; // bytes deste arquivo já somados no progresso
            Exception ultimo = null;
            for (int tentativa = 1; tentativa <= 5; tentativa++)
            {
                try
                {
                    await BaixarArquivoAsync(e, est, contado, ct);
                    est.Somar(e.Tamanho - contado[0], false);
                    return;
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                catch (ArquivoEmUsoException) { throw; }
                catch (Exception ex)
                {
                    ultimo = ex;
                    log("Tentativa " + tentativa + " falhou em " + e.Caminho + ": " + ex.Message);
                    if (tentativa < 5) await Task.Delay(1500 * tentativa, ct);
                }
            }
            throw new Exception("não consegui baixar " + e.Caminho + ": " + ultimo.Message);
        }

        async Task BaixarArquivoAsync(EntradaArquivo e, EstadoProgresso est, long[] contado, CancellationToken ct)
        {
            string destino = CaminhoLocal(e.Caminho);
            string tmp = destino + ".velaris_baixando";
            Directory.CreateDirectory(Path.GetDirectoryName(destino));

            long existente = File.Exists(tmp) ? new FileInfo(tmp).Length : 0;
            if (existente > e.Tamanho) { File.Delete(tmp); existente = 0; }
            est.Somar(existente - contado[0], false); contado[0] = existente;

            // arquivo vazio: não há o que baixar, só criar
            if (e.Tamanho == 0 && !File.Exists(tmp)) File.WriteAllBytes(tmp, new byte[0]);

            if (existente < e.Tamanho)
            {
                est.Detalhe = e.Caminho;
                var req = new HttpRequestMessage(HttpMethod.Get, UrlArquivo(e.Caminho));
                if (existente > 0) req.Headers.Range = new RangeHeaderValue(existente, null);
                using (var resp = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct))
                {
                    if (resp.StatusCode == HttpStatusCode.OK && existente > 0) { est.Somar(-existente, false); contado[0] = 0; existente = 0; } // servidor ignorou o Range
                    else if (resp.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable) { File.Delete(tmp); est.Somar(-existente, false); contado[0] = 0; throw new Exception("retomada recusada, baixando de novo"); }
                    else if (resp.StatusCode != HttpStatusCode.OK && resp.StatusCode != HttpStatusCode.PartialContent) throw new Exception("HTTP " + (int)resp.StatusCode + " " + resp.ReasonPhrase);

                    using (var origem = await resp.Content.ReadAsStreamAsync())
                    using (var fs = new FileStream(tmp, existente > 0 ? FileMode.Append : FileMode.Create, FileAccess.Write, FileShare.None, TamanhoBloco))
                    {
                        var buf = new byte[256 * 1024];
                        long recebidos = existente;
                        while (true)
                        {
                            var leitura = origem.ReadAsync(buf, 0, buf.Length, ct);
                            var vencedor = await Task.WhenAny(leitura, Task.Delay(TempoSemDados, ct));
                            if (vencedor != leitura) throw new TimeoutException("sem dados há " + (int)TempoSemDados.TotalSeconds + " s");
                            int n = await leitura;
                            if (n <= 0) break;
                            fs.Write(buf, 0, n);
                            recebidos += n;
                            est.Somar(n, true); contado[0] += n;
                            if (recebidos > e.Tamanho)
                            {
                                fs.Close();
                                File.Delete(tmp);
                                est.Somar(-contado[0], false); contado[0] = 0;
                                throw new Exception("o servidor enviou mais bytes que o esperado");
                            }
                        }
                    }
                }
            }

            if (new FileInfo(tmp).Length != e.Tamanho) throw new Exception("download interrompido; retomando");
            string sha = Sha256Arquivo(tmp, null, ct);
            if (!string.Equals(sha, e.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                File.Delete(tmp); est.Somar(-contado[0], false); contado[0] = 0;
                throw new Exception("arquivo baixado corrompido (hash diferente)");
            }

            Substituir(tmp, destino);
            GuardarNoCache(e.Caminho, destino, sha);
            SalvarCache(false);
        }

        string UrlArquivo(string caminho)
        {
            var partes = caminho.Split('/');
            for (int i = 0; i < partes.Length; i++) partes[i] = Uri.EscapeDataString(partes[i]);
            return UrlBase + "files/" + string.Join("/", partes);
        }

        static void Substituir(string tmp, string destino)
        {
            try
            {
                if (File.Exists(destino))
                {
                    File.SetAttributes(destino, FileAttributes.Normal);
                    File.Delete(destino);
                }
                File.Move(tmp, destino);
            }
            catch (IOException ex) { throw new ArquivoEmUsoException(destino, ex); }
            catch (UnauthorizedAccessException ex) { throw new ArquivoEmUsoException(destino, ex); }
        }

        public void RemoverObsoletos(Manifesto m, ResultadoAtualizacao r)
        {
            foreach (var rel in m.Remover)
            {
                var p = CaminhoLocal(rel);
                if (File.Exists(p))
                {
                    try { File.SetAttributes(p, FileAttributes.Normal); File.Delete(p); r.ArquivosRemovidos++; log("Removido " + rel); }
                    catch (Exception ex) { log("Não consegui remover " + rel + ": " + ex.Message); }
                }
                lock (travaCache) if (cache.Remove(rel)) cacheSujo = true;
            }
            SalvarCache(true);
        }

        // ---------- auto-atualização do launcher ----------

        /// <summary>Se o manifesto traz um launcher diferente do que está rodando, baixa como .novo e devolve true (o chamador reinicia).</summary>
        public async Task<bool> AtualizarLauncherAsync(Manifesto m, string exeAtual, string argumentos, CancellationToken ct)
        {
            string nome = Path.GetFileName(exeAtual);
            EntradaArquivo e = null;
            foreach (var x in m.Arquivos) if (string.Equals(x.Caminho, nome, StringComparison.OrdinalIgnoreCase)) e = x;
            if (e == null) return false;

            var fi = new FileInfo(exeAtual);
            if (fi.Length == e.Tamanho && string.Equals(Sha256Arquivo(exeAtual, null, ct), e.Sha256, StringComparison.OrdinalIgnoreCase)) return false;

            log("Launcher novo disponível; baixando.");
            string novo = exeAtual + ".novo";
            string tmp = novo + ".velaris_baixando";
            if (File.Exists(tmp)) File.Delete(tmp);
            var req = new HttpRequestMessage(HttpMethod.Get, UrlArquivo(e.Caminho));
            using (var resp = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct))
            {
                resp.EnsureSuccessStatusCode();
                using (var origem = await resp.Content.ReadAsStreamAsync())
                using (var fs = new FileStream(tmp, FileMode.Create))
                    await origem.CopyToAsync(fs, TamanhoBloco, ct);
            }
            if (new FileInfo(tmp).Length != e.Tamanho || !string.Equals(Sha256Arquivo(tmp, null, ct), e.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                File.Delete(tmp);
                throw new Exception("launcher baixado corrompido");
            }
            if (File.Exists(novo)) File.Delete(novo);
            File.Move(tmp, novo);

            // troca o exe depois que este processo fechar e reabre
            var psi = new ProcessStartInfo
            {
                FileName = "cmd.exe",
                Arguments = "/c ping -n 3 127.0.0.1 >nul & move /y \"" + novo + "\" \"" + exeAtual + "\" & start \"\" \"" + exeAtual + "\" " + argumentos,
                WorkingDirectory = Raiz,
                CreateNoWindow = true,
                WindowStyle = ProcessWindowStyle.Hidden,
                UseShellExecute = false
            };
            Process.Start(psi);
            return true;
        }

        // ---------- utilitários ----------

        async Task<byte[]> BaixarBytesAsync(string nome, TimeSpan limite, CancellationToken ct)
        {
            using (var cts = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                cts.CancelAfter(limite);
                var url = UrlBase + nome + "?t=" + DateTime.UtcNow.Ticks.ToString(CultureInfo.InvariantCulture);
                try
                {
                    using (var resp = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cts.Token))
                    {
                        if (!resp.IsSuccessStatusCode) throw new Exception("HTTP " + (int)resp.StatusCode + " em " + nome);
                        return await resp.Content.ReadAsByteArrayAsync();
                    }
                }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                {
                    throw new TimeoutException("tempo esgotado ao baixar " + nome);
                }
            }
        }

        public static string Sha256Arquivo(string caminho, Action<long> progresso, CancellationToken ct)
        {
            using (var sha = SHA256.Create())
            using (var fs = new FileStream(caminho, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, TamanhoBloco, FileOptions.SequentialScan))
            {
                var buf = new byte[TamanhoBloco];
                long lidos = 0;
                int n;
                while ((n = fs.Read(buf, 0, buf.Length)) > 0)
                {
                    ct.ThrowIfCancellationRequested();
                    sha.TransformBlock(buf, 0, n, null, 0);
                    lidos += n;
                    if (progresso != null) progresso(lidos);
                }
                sha.TransformFinalBlock(buf, 0, 0);
                var sb = new StringBuilder(64);
                foreach (var b in sha.Hash) sb.Append(b.ToString("x2"));
                return sb.ToString();
            }
        }

        void GuardarNoCache(string rel, string caminho, string sha)
        {
            var fi = new FileInfo(caminho);
            lock (travaCache)
            {
                cache[rel] = new[] { fi.Length.ToString(CultureInfo.InvariantCulture), fi.LastWriteTimeUtc.Ticks.ToString(CultureInfo.InvariantCulture), sha };
                cacheSujo = true;
            }
        }

        void CarregarCache()
        {
            try
            {
                if (!File.Exists(arquivoCache)) return;
                foreach (var l in File.ReadAllLines(arquivoCache, Encoding.UTF8))
                {
                    var c = l.Split('\t');
                    if (c.Length == 4) cache[c[3]] = new[] { c[0], c[1], c[2] };
                }
            }
            catch (Exception ex) { log("Cache ignorado: " + ex.Message); cache.Clear(); }
        }

        /// <summary>Grava o cache; sem <paramref name="agora"/>, no máximo a cada 5 s (são ~35 mil linhas).</summary>
        void SalvarCache(bool agora)
        {
            string texto;
            lock (travaCache)
            {
                if (!cacheSujo) return;
                if (!agora && relogioCache.ElapsedMilliseconds < 5000) return;
                var sb = new StringBuilder(cache.Count * 120);
                foreach (var kv in cache) sb.Append(kv.Value[0]).Append('\t').Append(kv.Value[1]).Append('\t').Append(kv.Value[2]).Append('\t').Append(kv.Key).Append('\n');
                texto = sb.ToString();
                cacheSujo = false;
                relogioCache.Restart();
            }
            try
            {
                lock (arquivoCache)
                {
                    File.WriteAllText(arquivoCache + ".tmp", texto, Encoding.UTF8);
                    if (File.Exists(arquivoCache)) File.Delete(arquivoCache);
                    File.Move(arquivoCache + ".tmp", arquivoCache);
                }
            }
            catch (Exception ex) { log("Não consegui gravar o cache: " + ex.Message); }
        }
    }

    public class ErroAssinatura : Exception
    {
        public ErroAssinatura(string m) : base(m) { }
    }

    public class ArquivoEmUsoException : Exception
    {
        public ArquivoEmUsoException(string arquivo, Exception interna)
            : base("não foi possível substituir " + Path.GetFileName(arquivo) + ". Se o jogo estiver aberto, feche-o e tente de novo.", interna) { }
    }

    public class MedidorVelocidade
    {
        readonly Stopwatch sw = Stopwatch.StartNew();
        readonly Queue<KeyValuePair<long, long>> amostras = new Queue<KeyValuePair<long, long>>(); // (ms, bytes acumulados)
        long acumulado;

        public void Zerar() { lock (amostras) { amostras.Clear(); acumulado = 0; } }

        public void Registrar(long bytes)
        {
            lock (amostras)
            {
                acumulado += bytes;
                long agora = sw.ElapsedMilliseconds;
                amostras.Enqueue(new KeyValuePair<long, long>(agora, acumulado));
                while (amostras.Count > 1 && agora - amostras.Peek().Key > 4000) amostras.Dequeue();
            }
        }

        public double BytesPorSegundo
        {
            get
            {
                lock (amostras)
                {
                    if (amostras.Count < 2) return 0;
                    var primeiro = amostras.Peek();
                    long agora = sw.ElapsedMilliseconds;
                    if (agora - primeiro.Key > 6000) return 0; // parado
                    long dt = agora - primeiro.Key;
                    return dt <= 200 ? 0 : (acumulado - primeiro.Value) * 1000.0 / dt;
                }
            }
        }
    }
}
