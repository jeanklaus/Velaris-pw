using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;

namespace Velaris
{
    /// <summary>Cores do site (publico/estilo.css).</summary>
    static class Tema
    {
        public static readonly Color Fundo = Color.FromArgb(8, 13, 36);
        public static readonly Color Superficie = Color.FromArgb(21, 30, 59);
        public static readonly Color Ouro = Color.FromArgb(212, 175, 112);
        public static readonly Color OuroClaro = Color.FromArgb(242, 217, 164);
        public static readonly Color OuroEscuro = Color.FromArgb(167, 124, 64);
        public static readonly Color Texto = Color.FromArgb(245, 243, 255);
        public static readonly Color Secundario = Color.FromArgb(181, 190, 216);
        public static readonly Color Discreto = Color.FromArgb(161, 171, 197);
        public static readonly Color Lavanda = Color.FromArgb(196, 181, 253);
        public static readonly Color Violeta = Color.FromArgb(139, 92, 246);
        public static readonly Color Borda = Color.FromArgb(55, 64, 91);
        public static readonly Color Sucesso = Color.FromArgb(142, 227, 172);
        public static readonly Color Erro = Color.FromArgb(255, 166, 166);
        public static readonly Color Alerta = Color.FromArgb(255, 218, 136);
        public static readonly Color TextoBotao = Color.FromArgb(26, 20, 48);
    }

    /// <summary>Fontes do site, embutidas no exe (Cinzel nos títulos, Inter no texto).</summary>
    static class Fontes
    {
        static readonly PrivateFontCollection colecao = new PrivateFontCollection();
        static readonly Dictionary<string, FontFamily> familias = new Dictionary<string, FontFamily>();
        static readonly Dictionary<string, Font> cache = new Dictionary<string, Font>();

        static Fontes()
        {
            foreach (var nome in new[] { "velaris-cinzel.ttf", "velaris-inter.ttf", "velaris-inter-semi.ttf" })
            {
                try
                {
                    var dados = Recursos.Bytes(nome);
                    var p = Marshal.AllocCoTaskMem(dados.Length);   // fica alocado enquanto o programa roda
                    Marshal.Copy(dados, 0, p, dados.Length);
                    colecao.AddMemoryFont(p, dados.Length);
                }
                catch { }
            }
            foreach (var f in colecao.Families) familias[f.Name] = f;
        }

        static Font Obter(string familia, string reserva, float px)
        {
            string chave = familia + "|" + px;
            Font f;
            if (cache.TryGetValue(chave, out f)) return f;
            FontFamily ff;
            f = familias.TryGetValue(familia, out ff)
                ? new Font(ff, px, FontStyle.Regular, GraphicsUnit.Pixel)
                : new Font(reserva, px, FontStyle.Regular, GraphicsUnit.Pixel);
            cache[chave] = f;
            return f;
        }

        public static Font Titulo(float px) { return Obter("Velaris Cinzel", "Georgia", px); }
        public static Font Texto(float px) { return Obter("Velaris Inter", "Segoe UI", px); }
        public static Font Forte(float px) { return Obter("Velaris Inter Semi", "Segoe UI Semibold", px); }
    }

    static class Recursos
    {
        public static byte[] Bytes(string nome)
        {
            var asm = Assembly.GetExecutingAssembly();
            foreach (var r in asm.GetManifestResourceNames())
                if (r.EndsWith("." + nome, StringComparison.OrdinalIgnoreCase))
                    using (var s = asm.GetManifestResourceStream(r))
                    using (var ms = new MemoryStream())
                    {
                        s.CopyTo(ms);
                        return ms.ToArray();
                    }
            throw new FileNotFoundException("recurso " + nome);
        }

        public static Image Imagem(string nome)
        {
            return Image.FromStream(new MemoryStream(Bytes(nome)));
        }
    }

    static class Desenho
    {
        public static GraphicsPath Arredondado(RectangleF r, float raio)
        {
            var p = new GraphicsPath();
            float d = raio * 2;
            if (raio <= 0) { p.AddRectangle(r); return p; }
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        public static Color Alfa(Color c, int a) { return Color.FromArgb(Math.Max(0, Math.Min(255, a)), c); }

        /// <summary>Gradiente dourado do site (--ouro-metal).</summary>
        public static Brush OuroMetal(RectangleF r, float brilho)
        {
            var b = new LinearGradientBrush(new RectangleF(r.X - 1, r.Y - 1, r.Width + 2, r.Height + 2), Color.Black, Color.Black, 20f);
            var cb = new ColorBlend
            {
                Colors = new[] { Clarear(Color.FromArgb(245, 220, 167), brilho), Clarear(Color.FromArgb(223, 187, 127), brilho), Clarear(Color.FromArgb(212, 170, 107), brilho) },
                Positions = new[] { 0f, 0.51f, 1f }
            };
            b.InterpolationColors = cb;
            return b;
        }

        public static Color Clarear(Color c, float f)
        {
            if (f == 0) return c;
            if (f > 0) return Color.FromArgb(c.A, c.R + (int)((255 - c.R) * f), c.G + (int)((255 - c.G) * f), c.B + (int)((255 - c.B) * f));
            f = -f;
            return Color.FromArgb(c.A, (int)(c.R * (1 - f)), (int)(c.G * (1 - f)), (int)(c.B * (1 - f)));
        }

        // ---- sigilo do site (img/velaris/sigilo.svg, viewBox 52x52); o mesmo desenho está em gerar_arte.py ----
        static readonly PointF[] Contorno = P(26, 3, 30, 8, 40, 12, 41, 23, 39, 32, 26, 45, 13, 32, 11, 23, 12, 12, 22, 8);
        static readonly PointF[][] Linhas =
        {
            P(15, 14, 26, 9, 37, 14), P(15, 31, 26, 41, 37, 31), P(7, 19, 15, 24), P(45, 19, 37, 24), P(5, 15, 15, 19), P(47, 15, 37, 19)
        };
        static readonly PointF[] LetraV = P(14, 15, 24, 15, 21, 17, 26.5f, 31, 32, 17, 29, 15, 38, 15, 34.9f, 18, 26.1f, 37, 25.1f, 37, 17, 18);
        static readonly PointF[] Estrela1 = P(26, 0, 27.2f, 3.3f, 30, 4.5f, 27.2f, 5.5f, 26, 9, 24.8f, 5.5f, 22, 4.5f, 24.8f, 3.3f);
        static readonly PointF[] Estrela2 = P(26, 44, 27.3f, 47.1f, 30, 48, 27.3f, 48.9f, 26, 52, 24.7f, 48.9f, 22, 48, 24.7f, 47.1f);

        static PointF[] P(params float[] v)
        {
            var r = new PointF[v.Length / 2];
            for (int i = 0; i < r.Length; i++) r[i] = new PointF(v[2 * i], v[2 * i + 1]);
            return r;
        }

        public static void Sigilo(Graphics g, float x, float y, float tamanho, float brilho)
        {
            var estado = g.Save();
            g.TranslateTransform(x, y);
            g.ScaleTransform(tamanho / 52f, tamanho / 52f);
            if (brilho > 0)
                using (var halo = new GraphicsPath())
                {
                    halo.AddEllipse(-8, -6, 68, 64);
                    using (var pb = new PathGradientBrush(halo) { CenterColor = Alfa(Tema.Ouro, (int)(70 * brilho)), SurroundColors = new[] { Color.Transparent } })
                        g.FillPath(pb, halo);
                }
            using (var caneta = new Pen(Tema.Ouro, 1.15f) { LineJoin = LineJoin.Round, StartCap = LineCap.Round, EndCap = LineCap.Round })
            {
                g.DrawPolygon(caneta, Contorno);
                foreach (var l in Linhas) g.DrawLines(caneta, l);
            }
            using (var b = new SolidBrush(Tema.OuroClaro))
            {
                g.FillPolygon(b, LetraV);
                g.FillPolygon(b, Estrela1);
                g.FillPolygon(b, Estrela2);
            }
            g.Restore(estado);
        }

        /// <summary>Texto com espaçamento entre letras (como o letter-spacing do site).</summary>
        public static void TextoEspacado(Graphics g, string s, Font f, Brush b, float x, float y, float espaco)
        {
            // cada letra vira contorno vetorial (DrawString letra a letra some com a pontuação)
            using (var fmt = (StringFormat)StringFormat.GenericTypographic.Clone())
            using (var caminho = new GraphicsPath())
            {
                fmt.FormatFlags |= StringFormatFlags.MeasureTrailingSpaces;
                foreach (char c in s)
                {
                    var t = c.ToString();
                    if (c != ' ') caminho.AddString(t, f.FontFamily, (int)f.Style, f.Size, new PointF(x, y), fmt);
                    x += g.MeasureString(t, f, 1000, fmt).Width + espaco;
                }
                g.FillPath(b, caminho);
            }
        }

        public static float LarguraEspacada(Graphics g, string s, Font f, float espaco)
        {
            float w = 0;
            using (var fmt = (StringFormat)StringFormat.GenericTypographic.Clone())
            {
                fmt.FormatFlags |= StringFormatFlags.MeasureTrailingSpaces;
                foreach (char c in s) w += g.MeasureString(c.ToString(), f, 1000, fmt).Width + espaco;
            }
            return w - espaco;
        }
    }

    /// <summary>Uma área clicável desenhada pela própria janela (botão, link, ícone).</summary>
    class Elemento
    {
        public RectangleF Area;
        public bool Visivel = true, Habilitado = true, Sobre, Pressionado;
        public string Texto = "";
        public string Dica;
        public Action Clique;
        public Action<Graphics, Elemento> Desenhar;
    }

    /// <summary>Uma notícia do noticias.txt.</summary>
    class Noticia
    {
        public string Data = "", Titulo = "", Corpo = "";

        /// <summary>
        /// Formato: cada notícia começa com "## data | título"; as linhas seguintes são o texto.
        /// Linhas que começam com '#' sozinho são comentários. Sem "##", o arquivo inteiro vira uma notícia.
        /// </summary>
        public static List<Noticia> Ler(string texto)
        {
            var lista = new List<Noticia>();
            Noticia atual = null;
            var corpo = new System.Text.StringBuilder();
            Action fechar = () =>
            {
                if (atual != null) { atual.Corpo = corpo.ToString().Trim(); lista.Add(atual); }
                corpo.Clear();
            };
            foreach (var bruta in (texto ?? "").Replace("\r\n", "\n").Split('\n'))
            {
                var l = bruta.TrimEnd();
                if (l.StartsWith("##"))
                {
                    fechar();
                    atual = new Noticia();
                    var cab = l.Substring(2).Trim();
                    int bar = cab.IndexOf('|');
                    if (bar >= 0) { atual.Data = cab.Substring(0, bar).Trim(); atual.Titulo = cab.Substring(bar + 1).Trim(); }
                    else atual.Titulo = cab;
                    continue;
                }
                if (l.StartsWith("#")) continue;
                if (atual == null) atual = new Noticia();
                corpo.Append(l).Append('\n');
            }
            fechar();
            lista.RemoveAll(n => n.Titulo.Length == 0 && n.Corpo.Length == 0);
            return lista;
        }
    }
}
