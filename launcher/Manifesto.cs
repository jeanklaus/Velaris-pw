using System;
using System.Collections.Generic;
using System.Globalization;

namespace Velaris
{
    /// <summary>Um arquivo do cliente, como listado no manifesto publicado.</summary>
    public class EntradaArquivo
    {
        public string Caminho;   // relativo à pasta do jogo, separador '/', ex.: element/configs.pck
        public long Tamanho;
        public string Sha256;    // 64 hex minúsculos
        public bool SoInicial;   // o jogo regrava este arquivo: só criar se faltar, nunca sobrescrever
    }

    /// <summary>
    /// Formato do manifest.txt (UTF-8, campos separados por TAB):
    ///   # velaris manifest 1
    ///   versao&lt;TAB&gt;2026.12.19-1
    ///   gerado&lt;TAB&gt;2026-12-19T22:00:00
    ///   arquivo&lt;TAB&gt;sha256&lt;TAB&gt;tamanho&lt;TAB&gt;caminho
    ///   inicial&lt;TAB&gt;sha256&lt;TAB&gt;tamanho&lt;TAB&gt;caminho   (criado só se faltar)
    ///   remover&lt;TAB&gt;caminho
    /// Linhas com chaves desconhecidas são ignoradas (compatibilidade futura).
    /// </summary>
    public class Manifesto
    {
        public string Versao = "";
        public string Gerado = "";
        public List<EntradaArquivo> Arquivos = new List<EntradaArquivo>();
        public List<string> Remover = new List<string>();

        public long TamanhoTotal
        {
            get { long t = 0; foreach (var e in Arquivos) t += e.Tamanho; return t; }
        }

        public static Manifesto Analisar(string texto)
        {
            var m = new Manifesto();
            var linhas = texto.Replace("\r\n", "\n").Split('\n');
            if (linhas.Length == 0 || !linhas[0].StartsWith("# velaris manifest 1"))
                throw new Exception("manifesto em formato desconhecido");

            foreach (var linha in linhas)
            {
                if (linha.Length == 0 || linha[0] == '#') continue;
                var c = linha.Split('\t');
                switch (c[0])
                {
                    case "versao":
                        m.Versao = c.Length > 1 ? c[1].Trim() : "";
                        break;
                    case "gerado":
                        m.Gerado = c.Length > 1 ? c[1].Trim() : "";
                        break;
                    case "arquivo":
                    case "inicial":
                        if (c.Length < 4) throw new Exception("linha de arquivo inválida: " + linha);
                        var e = new EntradaArquivo
                        {
                            Sha256 = c[1].Trim().ToLowerInvariant(),
                            Tamanho = long.Parse(c[2].Trim(), CultureInfo.InvariantCulture),
                            Caminho = c[3].Trim(),
                            SoInicial = c[0] == "inicial"
                        };
                        if (e.Sha256.Length != 64) throw new Exception("sha256 inválido: " + linha);
                        ValidarCaminho(e.Caminho);
                        m.Arquivos.Add(e);
                        break;
                    case "remover":
                        if (c.Length < 2) throw new Exception("linha de remoção inválida: " + linha);
                        ValidarCaminho(c[1].Trim());
                        m.Remover.Add(c[1].Trim());
                        break;
                }
            }
            if (m.Versao.Length == 0) throw new Exception("manifesto sem versão");
            return m;
        }

        /// <summary>Só caminhos relativos simples, dentro da pasta do jogo.</summary>
        static void ValidarCaminho(string p)
        {
            if (string.IsNullOrEmpty(p) || p.StartsWith("/") || p.Contains("\\") || p.Contains(":")
                || p == ".." || p.StartsWith("../") || p.Contains("/../") || p.EndsWith("/..") || p == "." || p.Contains("/./"))
                throw new Exception("caminho inválido no manifesto: " + p);
        }
    }
}
