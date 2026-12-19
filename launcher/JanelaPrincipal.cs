using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Velaris
{
    /// <summary>
    /// Janela do launcher. Tudo é desenhado aqui mesmo (fundo, botões, barra, notícias) em coordenadas lógicas de
    /// 1024x576, multiplicadas pela escala da tela; assim fica nítido em 100 %, 125 %, 150 % ou 200 %.
    /// </summary>
    public class JanelaPrincipal : Form
    {
        public const string VersaoLauncher = "2.0";
        public const string UrlPadrao = "https://velarisonline.com/jogo/";
        public const string UrlSite = "https://velarisonline.com";
        const string ArgumentosJogo = "game:cpw nocheck startbypatcher";
        const float L = 1024, A = 576;            // tamanho lógico

        enum Modo { Instalar, Normal }

        readonly Opcoes opcoes;
        string raiz, arquivoLog, urlBase, pastaInstalar;
        Atualizador atualizador;
        Manifesto manifesto;
        Modo modo;
        CancellationTokenSource cancelamento;
        readonly EstadoProgresso estado = new EstadoProgresso();
        bool ocupado, baixando, mostrarBarra, noticiasCarregadas;
        string status = "Iniciando...", detalhe = "", versaoJogo = "";
        Color corStatus = Tema.Texto;
        List<Noticia> noticias = new List<Noticia>();
        float rolagem, alturaNoticias;
        string problemaInstalar;

        float E = 1f;                              // escala da tela
        Bitmap fundoPronto;
        readonly Image fundo;
        readonly System.Windows.Forms.Timer relogio = new System.Windows.Forms.Timer();
        readonly Stopwatch animacao = Stopwatch.StartNew();
        readonly List<Elemento> elementos = new List<Elemento>();
        Elemento sobre, pressionado, btPrincipal, lnkVerificar, lnkPasta, lnkAlterar;
        readonly ToolTip dica = new ToolTip();

        static readonly RectangleF CartaoNoticias = new RectangleF(32, 92, 452, 300);
        static readonly RectangleF AreaNoticias = new RectangleF(52, 144, 412, 232);
        static readonly RectangleF Barra = new RectangleF(32, 484, 680, 8);
        static readonly RectangleF AreaInferior = new RectangleF(0, 430, L, A - 430);

        public JanelaPrincipal(Opcoes opcoes)
        {
            this.opcoes = opcoes;
            raiz = AppDomain.CurrentDomain.BaseDirectory.TrimEnd('\\', '/');
            modo = Instalacao.TemJogo(raiz) ? Modo.Normal : Modo.Instalar;
            arquivoLog = modo == Modo.Normal ? Path.Combine(raiz, "velaris_launcher.log") : Path.Combine(Path.GetTempPath(), "velaris_launcher.log");
            urlBase = LerUrl(raiz);
            atualizador = new Atualizador(raiz, urlBase, Log);
            pastaInstalar = Instalacao.PastaPadrao;

            try { fundo = Recursos.Imagem("fundo.jpg"); } catch { fundo = null; }
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }

            Text = "Velaris";
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.CenterScreen;
            BackColor = Tema.Fundo;
            AutoScaleMode = AutoScaleMode.None;
            DoubleBuffered = true;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            KeyPreview = true;

            using (var g = CreateGraphics()) E = g.DpiX / 96f;
            var tela = Screen.FromPoint(Cursor.Position).WorkingArea;
            E = Math.Min(E, Math.Min(tela.Width * 0.96f / L, tela.Height * 0.96f / A));
            ClientSize = new Size((int)Math.Round(L * E), (int)Math.Round(A * E));

            MontarElementos();
            relogio.Interval = 50;
            relogio.Tick += (s, e) => Tique();
            relogio.Start();

            Log("Launcher " + VersaoLauncher + " em " + raiz + " | servidor " + urlBase + " | modo " + modo);
            Shown += async (s, e) => await ComecarAsync();
            FormClosing += AoFechar;
            MouseWheel += AoRolar;
            KeyDown += (s, e) => { if (e.KeyCode == Keys.Escape && !baixando) Close(); };
        }

        // ------------------------------------------------------------------ janela sem borda

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.Style |= 0x00020000 | 0x00080000;  // WS_MINIMIZEBOX | WS_SYSMENU: minimizar pela barra de tarefas
                cp.ClassStyle |= 0x00020000;          // CS_DROPSHADOW
                return cp;
            }
        }

        [DllImport("dwmapi.dll")]
        static extern int DwmSetWindowAttribute(IntPtr hwnd, int atributo, ref int valor, int tamanho);

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            try { int redondo = 2; DwmSetWindowAttribute(Handle, 33, ref redondo, 4); } catch { } // cantos arredondados no Windows 11
        }

        protected override void WndProc(ref Message m)
        {
            base.WndProc(ref m);
            if (m.Msg == 0x84 && (int)m.Result == 1)    // WM_NCHITTEST/HTCLIENT: a faixa de cima arrasta a janela
            {
                var p = PointToClient(new Point((short)((long)m.LParam & 0xFFFF), (short)(((long)m.LParam >> 16) & 0xFFFF)));
                var lp = new PointF(p.X / E, p.Y / E);
                if (lp.Y < 72 && ElementoEm(lp) == null) m.Result = (IntPtr)2;
            }
        }

        // ------------------------------------------------------------------ elementos

        Elemento Novo(RectangleF area, string texto, Action clique, Action<Graphics, Elemento> desenhar)
        {
            var e = new Elemento { Area = area, Texto = texto, Clique = clique, Desenhar = desenhar };
            elementos.Add(e);
            return e;
        }

        void MontarElementos()
        {
            // botões da janela
            Novo(new RectangleF(L - 40, 14, 28, 28), "", () => Close(), DesenharFechar).Dica = "Fechar";
            Novo(new RectangleF(L - 74, 14, 28, 28), "", () => WindowState = FormWindowState.Minimized, DesenharMinimizar).Dica = "Minimizar";

            // links do site, alinhados à direita
            var links = new[] { new[] { "Doações", "/doacoes" }, new[] { "Guia", "/guia" }, new[] { "Ranking", "/ranking" }, new[] { "Cadastro", "/cadastro" }, new[] { "Site", "/" } };
            float x = L - 96;
            using (var bmp = new Bitmap(1, 1))
            using (var g = Graphics.FromImage(bmp))
            {
                g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                foreach (var l in links)
                {
                    float w = g.MeasureString(l[0], Fontes.Forte(13), 400, StringFormat.GenericTypographic).Width;
                    x -= w;
                    string url = UrlSite + l[1];
                    Novo(new RectangleF(x - 6, 18, w + 12, 26), l[0], () => Abrir(url), DesenharLink);
                    x -= 18;
                }
            }

            btPrincipal = Novo(new RectangleF(744, 452, 248, 64), "JOGAR", () => CliquePrincipal(), DesenharBotaoPrincipal);
            btPrincipal.Habilitado = false;
            lnkVerificar = Novo(new RectangleF(28, 528, 126, 24), "Verificar arquivos", async () => await IniciarAsync(true), DesenharLinkPequeno);
            lnkVerificar.Dica = "Confere todos os arquivos do jogo e baixa de novo o que estiver diferente";
            lnkPasta = Novo(new RectangleF(166, 528, 98, 24), "Abrir a pasta", () => Abrir(raiz), DesenharLinkPequeno);
            lnkAlterar = Novo(new RectangleF(404, 290, 64, 34), "Alterar", () => EscolherPasta(), DesenharLinkPequeno);
            AtualizarElementos();
        }

        void AtualizarElementos()
        {
            bool instalar = modo == Modo.Instalar;
            lnkVerificar.Visivel = !instalar;
            lnkPasta.Visivel = !instalar;
            lnkVerificar.Habilitado = !ocupado;
            lnkAlterar.Visivel = instalar && !ocupado;
            Invalidate();
        }

        Elemento ElementoEm(PointF p)
        {
            for (int i = elementos.Count - 1; i >= 0; i--)
            {
                var e = elementos[i];
                if (e.Visivel && e.Area.Contains(p)) return e;
            }
            return null;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            var el = ElementoEm(new PointF(e.X / E, e.Y / E));
            if (el != sobre)
            {
                if (sobre != null) { sobre.Sobre = false; Invalidar(sobre.Area); }
                sobre = el;
                if (sobre != null) { sobre.Sobre = true; Invalidar(sobre.Area); }
                Cursor = sobre != null && sobre.Habilitado ? Cursors.Hand : Cursors.Default;
                dica.SetToolTip(this, sobre != null ? sobre.Dica : null);
            }
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (sobre != null) { sobre.Sobre = false; Invalidar(sobre.Area); sobre = null; }
            Cursor = Cursors.Default;
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;
            pressionado = ElementoEm(new PointF(e.X / E, e.Y / E));
            if (pressionado != null) { pressionado.Pressionado = true; Invalidar(pressionado.Area); }
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            var p = pressionado;
            pressionado = null;
            if (p == null) return;
            p.Pressionado = false;
            Invalidar(p.Area);
            if (p.Habilitado && p.Visivel && p.Area.Contains(new PointF(e.X / E, e.Y / E)) && p.Clique != null) p.Clique();
        }

        void AoRolar(object s, MouseEventArgs e)
        {
            var p = new PointF(e.X / E, e.Y / E);
            if (!CartaoNoticias.Contains(p) || modo != Modo.Normal) return;
            float max = Math.Max(0, alturaNoticias - AreaNoticias.Height);
            rolagem = Math.Max(0, Math.Min(max, rolagem - e.Delta / 120f * 48));
            Invalidar(CartaoNoticias);
        }

        void Invalidar(RectangleF r)
        {
            Invalidate(new Rectangle((int)((r.X - 4) * E), (int)((r.Y - 4) * E), (int)((r.Width + 8) * E) + 1, (int)((r.Height + 8) * E) + 1));
        }

        void Tique()
        {
            if (!ocupado) return;
            if (mostrarBarra)
            {
                var est = estado;
                detalhe = TextoProgresso(est);
            }
            Invalidar(AreaInferior);
        }

        // ------------------------------------------------------------------ pintura

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            if (fundoPronto != null) { fundoPronto.Dispose(); fundoPronto = null; }
        }

        void PrepararFundo()
        {
            if (ClientSize.Width <= 0 || ClientSize.Height <= 0) return;
            fundoPronto = new Bitmap(ClientSize.Width, ClientSize.Height);
            using (var g = Graphics.FromImage(fundoPronto))
            {
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.Clear(Tema.Fundo);
                if (fundo != null)
                {
                    // "cover": preenche a janela, cortando o excesso da imagem
                    float esc = Math.Max(fundoPronto.Width / (float)fundo.Width, fundoPronto.Height / (float)fundo.Height);
                    float w = fundo.Width * esc, h = fundo.Height * esc;
                    g.DrawImage(fundo, (fundoPronto.Width - w) * 0.62f, (fundoPronto.Height - h) / 2, w, h);
                }
                g.ScaleTransform(E, E);
                // escurece onde há texto: faixa de cima, lado esquerdo e base
                using (var b = new LinearGradientBrush(new RectangleF(0, -2, L, 124), Desenho.Alfa(Tema.Fundo, 215), Color.Transparent, 90f) { WrapMode = WrapMode.TileFlipXY })
                    g.FillRectangle(b, 0, 0, L, 120);
                using (var b = new LinearGradientBrush(new RectangleF(-2, 0, 644, A), Desenho.Alfa(Tema.Fundo, 150), Color.Transparent, 0f) { WrapMode = WrapMode.TileFlipXY })
                    g.FillRectangle(b, 0, 0, 640, A);
                // o retângulo do pincel é maior que o pintado: sem isso o GDI+ "repete" a cor final na primeira linha
                using (var b = new LinearGradientBrush(new RectangleF(0, 378, L, A - 376), Color.Transparent, Desenho.Alfa(Tema.Fundo, 242), 90f))
                {
                    b.WrapMode = WrapMode.TileFlipXY;
                    b.Blend = new Blend { Factors = new[] { 0f, 0.55f, 0.9f, 1f }, Positions = new[] { 0f, 0.35f, 0.7f, 1f } };
                    g.FillRectangle(b, 0, 380, L, A - 380);
                }
                // filete dourado sob o cabeçalho
                using (var b = new LinearGradientBrush(new RectangleF(24, 70, L - 48, 1), Color.Transparent, Color.Transparent, 0f))
                {
                    b.InterpolationColors = new ColorBlend { Colors = new[] { Color.Transparent, Desenho.Alfa(Tema.Ouro, 90), Desenho.Alfa(Tema.Ouro, 90), Color.Transparent }, Positions = new[] { 0f, 0.2f, 0.8f, 1f } };
                    g.FillRectangle(b, 24, 70, L - 48, 1);
                }
                // moldura fina
                using (var p = new Pen(Desenho.Alfa(Tema.Ouro, 70), 1f / E))
                    g.DrawRectangle(p, 0, 0, L - 1f / E, A - 1f / E);
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            if (fundoPronto == null) PrepararFundo();
            var g = e.Graphics;
            if (fundoPronto != null) g.DrawImageUnscaled(fundoPronto, 0, 0);
            g.ScaleTransform(E, E);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;

            DesenharCabecalho(g);
            if (modo == Modo.Instalar) DesenharInstalacao(g); else DesenharNoticias(g);
            DesenharRodape(g);
            foreach (var el in elementos) if (el.Visivel && el.Desenhar != null) el.Desenhar(g, el);
        }

        void DesenharCabecalho(Graphics g)
        {
            Desenho.Sigilo(g, 26, 13, 44, 0.8f);
            using (var b = new LinearGradientBrush(new RectangleF(80, 14, 190, 34), Color.FromArgb(245, 220, 167), Color.FromArgb(212, 170, 107), 90f))
                Desenho.TextoEspacado(g, "VELARIS", Fontes.Titulo(28), b, 80, 14, 3.2f);
            using (var b = new SolidBrush(Desenho.Alfa(Tema.Secundario, 220)))
                Desenho.TextoEspacado(g, "PERFECT WORLD  ·  1.7.6", Fontes.Forte(10.5f), b, 82, 47, 1.9f);
        }

        void DesenharCartao(Graphics g, RectangleF r)
        {
            using (var p = Desenho.Arredondado(r, 8))
            {
                using (var b = new LinearGradientBrush(r, Color.FromArgb(222, 27, 36, 62), Color.FromArgb(230, 14, 21, 43), 45f))
                    g.FillPath(b, p);
                using (var c = new Pen(Desenho.Alfa(Tema.Ouro, 82), 1f))
                    g.DrawPath(c, p);
            }
        }

        void DesenharTituloCartao(Graphics g, string t, RectangleF r)
        {
            using (var b = new SolidBrush(Tema.Ouro))
                Desenho.TextoEspacado(g, t, Fontes.Titulo(15), b, r.X + 20, r.Y + 17, 2.4f);
            using (var lb = new LinearGradientBrush(new RectangleF(r.X + 20, r.Y + 44, r.Width - 40, 1), Desenho.Alfa(Tema.Ouro, 120), Color.Transparent, 0f))
                g.FillRectangle(lb, r.X + 20, r.Y + 44, r.Width - 40, 1);
        }

        void DesenharNoticias(Graphics g)
        {
            var r = CartaoNoticias;
            DesenharCartao(g, r);
            DesenharTituloCartao(g, "NOTÍCIAS", r);

            var area = AreaNoticias;
            var estado0 = g.Save();
            g.SetClip(area);
            float y = area.Y - rolagem;
            var fmt = new StringFormat(StringFormat.GenericTypographic) { Trimming = StringTrimming.Word };
            fmt.FormatFlags &= ~StringFormatFlags.NoWrap;
            using (var bData = new SolidBrush(Tema.Ouro))
            using (var bTitulo = new SolidBrush(Tema.Texto))
            using (var bCorpo = new SolidBrush(Tema.Secundario))
            {
                if (noticias.Count == 0)
                {
                    g.DrawString(noticiasCarregadas ? "Nenhuma notícia por enquanto." : "Carregando notícias...", Fontes.Texto(13.5f), bCorpo, new RectangleF(area.X, y, area.Width - 10, 400), fmt);
                    y += 30;
                }
                for (int i = 0; i < noticias.Count; i++)
                {
                    var n = noticias[i];
                    if (i > 0)
                    {
                        using (var sep = new SolidBrush(Desenho.Alfa(Tema.Borda, 200))) g.FillRectangle(sep, area.X, y + 2, area.Width - 14, 1);
                        y += 16;
                    }
                    if (n.Data.Length > 0)
                    {
                        g.DrawString(n.Data.ToUpper(CultureInfo.GetCultureInfo("pt-BR")), Fontes.Forte(11), bData, area.X, y, fmt);
                        y += 18;
                    }
                    if (n.Titulo.Length > 0)
                    {
                        var h = g.MeasureString(n.Titulo, Fontes.Forte(15.5f), (int)(area.Width - 14), fmt).Height;
                        g.DrawString(n.Titulo, Fontes.Forte(15.5f), bTitulo, new RectangleF(area.X, y, area.Width - 14, h + 4), fmt);
                        y += h + 6;
                    }
                    if (n.Corpo.Length > 0)
                    {
                        var h = g.MeasureString(n.Corpo, Fontes.Texto(13.5f), (int)(area.Width - 14), fmt).Height;
                        g.DrawString(n.Corpo, Fontes.Texto(13.5f), bCorpo, new RectangleF(area.X, y, area.Width - 14, h + 4), fmt);
                        y += h + 4;
                    }
                }
            }
            alturaNoticias = y + rolagem - area.Y;
            g.Restore(estado0);

            // barra de rolagem fina e "esmaecido" embaixo quando há mais texto
            float max = alturaNoticias - area.Height;
            if (max > 1)
            {
                float trilho = area.Height, polegar = Math.Max(28, trilho * area.Height / alturaNoticias);
                float py = area.Y + (trilho - polegar) * (rolagem / max);
                using (var b = new SolidBrush(Desenho.Alfa(Tema.Borda, 160))) g.FillRectangle(b, area.Right - 3, area.Y, 2, trilho);
                using (var p = Desenho.Arredondado(new RectangleF(area.Right - 4, py, 4, polegar), 2))
                using (var b = new SolidBrush(Desenho.Alfa(Tema.Ouro, 170))) g.FillPath(b, p);
                if (rolagem < max - 1)
                    using (var b = new LinearGradientBrush(new RectangleF(area.X, area.Bottom - 26, area.Width, 26), Color.Transparent, Color.FromArgb(235, 15, 22, 44), 90f))
                        g.FillRectangle(b, area.X, area.Bottom - 25, area.Width - 8, 25);
            }
        }

        void DesenharInstalacao(Graphics g)
        {
            var r = CartaoNoticias;
            DesenharCartao(g, r);
            DesenharTituloCartao(g, "INSTALAR O VELARIS", r);
            var fmt = new StringFormat(StringFormat.GenericTypographic);
            fmt.FormatFlags &= ~StringFormatFlags.NoWrap;
            float x = r.X + 20, w = r.Width - 40;

            string tamanho = manifesto != null ? FormatarBytes(manifesto.TamanhoTotal) : "cerca de 32 GB";
            string texto = "O jogo (" + tamanho + ") será baixado para a pasta abaixo. A primeira vez demora; se precisar, pode fechar: "
                         + "o download continua de onde parou quando você abrir o Velaris de novo.";
            using (var b = new SolidBrush(Tema.Secundario))
                g.DrawString(texto, Fontes.Texto(13.5f), b, new RectangleF(x, r.Y + 60, w, 90), fmt);

            using (var b = new SolidBrush(Tema.Discreto))
                g.DrawString("PASTA DE INSTALAÇÃO", Fontes.Forte(10.5f), b, x, r.Y + 176, fmt);
            var campo = new RectangleF(x, r.Y + 196, w - 76, 34);
            using (var p = Desenho.Arredondado(campo, 6))
            {
                using (var b = new SolidBrush(Color.FromArgb(200, 8, 13, 36))) g.FillPath(b, p);
                using (var c = new Pen(Color.FromArgb(103, 114, 141), 1f)) g.DrawPath(c, p);
            }
            var fmtCampo = new StringFormat(StringFormat.GenericTypographic) { Trimming = StringTrimming.EllipsisPath, LineAlignment = StringAlignment.Center };
            fmtCampo.FormatFlags |= StringFormatFlags.NoWrap;
            using (var b = new SolidBrush(Tema.Texto))
                g.DrawString(pastaInstalar, Fontes.Texto(13.5f), b, new RectangleF(campo.X + 12, campo.Y, campo.Width - 24, campo.Height), fmtCampo);
            lnkAlterar.Area = new RectangleF(campo.Right + 8, campo.Y, 68, campo.Height);

            long livre = Instalacao.EspacoLivre(pastaInstalar);
            string linha; Color cor;
            if (problemaInstalar != null) { linha = problemaInstalar; cor = Tema.Erro; }
            else if (livre < 0) { linha = "Não consegui ler o espaço livre desse disco."; cor = Tema.Alerta; }
            else
            {
                long precisa = manifesto != null ? manifesto.TamanhoTotal + (1L << 30) : 0;
                bool falta = precisa > 0 && livre < precisa && !Instalacao.TemJogo(pastaInstalar);
                linha = "Espaço livre nesse disco: " + FormatarBytes(livre) + (falta ? "  ·  não cabe: libere espaço ou escolha outro disco" : "");
                cor = falta ? Tema.Erro : Tema.Discreto;
            }
            using (var b = new SolidBrush(cor))
                g.DrawString(linha, Fontes.Texto(12.5f), b, new RectangleF(x, r.Y + 240, w, 40), fmt);
        }

        void DesenharRodape(Graphics g)
        {
            var fmt = new StringFormat(StringFormat.GenericTypographic) { Trimming = StringTrimming.EllipsisCharacter };
            fmt.FormatFlags |= StringFormatFlags.NoWrap;
            using (var b = new SolidBrush(corStatus))
                g.DrawString(status, Fontes.Forte(15.5f), b, new RectangleF(32, 452, 600, 24), fmt);

            if (mostrarBarra)
            {
                double fr = estado.Fracao;
                string pct = ((int)Math.Floor(fr * 100)).ToString(CultureInfo.InvariantCulture) + "%";
                var fmtD = new StringFormat(StringFormat.GenericTypographic) { Alignment = StringAlignment.Far };
                using (var b = new SolidBrush(Tema.OuroClaro))
                    g.DrawString(pct, Fontes.Titulo(17), b, new RectangleF(Barra.Right - 90, 451, 90, 26), fmtD);

                using (var p = Desenho.Arredondado(Barra, 4))
                {
                    using (var b = new SolidBrush(Color.FromArgb(26, 255, 255, 255))) g.FillPath(b, p);
                    using (var c = new Pen(Desenho.Alfa(Tema.Borda, 220), 1f)) g.DrawPath(c, p);
                }
                float w = (float)(Barra.Width * fr);
                if (w >= 2)
                {
                    var cheio = new RectangleF(Barra.X, Barra.Y, Math.Max(8, w), Barra.Height);
                    using (var p = Desenho.Arredondado(cheio, 4))
                    {
                        using (var b = Desenho.OuroMetal(cheio, 0)) g.FillPath(b, p);
                        if (ocupado)
                        {   // brilho que corre pela barra enquanto trabalha
                            float t = (float)(animacao.ElapsedMilliseconds % 1800) / 1800f;
                            float cx = Barra.X - 120 + (cheio.Width + 240) * t;
                            var faixa = new RectangleF(cx - 60, Barra.Y, 120, Barra.Height);
                            using (var b = new LinearGradientBrush(faixa, Color.Transparent, Color.Transparent, 0f))
                            {
                                b.InterpolationColors = new ColorBlend { Colors = new[] { Color.Transparent, Color.FromArgb(150, 255, 248, 225), Color.Transparent }, Positions = new[] { 0f, 0.5f, 1f } };
                                var est0 = g.Save();
                                g.SetClip(p);
                                g.FillRectangle(b, faixa);
                                g.Restore(est0);
                            }
                        }
                    }
                    using (var glow = new SolidBrush(Desenho.Alfa(Tema.Ouro, 40)))
                        g.FillEllipse(glow, Barra.X + w - 10, Barra.Y - 8, 20, 24);
                }
            }

            using (var b = new SolidBrush(Tema.Discreto))
                g.DrawString(detalhe, Fontes.Texto(12.5f), b, new RectangleF(32, mostrarBarra ? 500 : 482, 680, 20), fmt);

            if (lnkVerificar.Visivel && lnkPasta.Visivel)
                using (var b = new SolidBrush(Desenho.Alfa(Tema.Discreto, 150)))
                    g.DrawString("·", Fontes.Forte(12.5f), b, lnkPasta.Area.X - 9, 531, StringFormat.GenericTypographic);

            var fmtC = new StringFormat(StringFormat.GenericTypographic) { Alignment = StringAlignment.Center };
            string ver = "Launcher " + VersaoLauncher + (versaoJogo.Length > 0 ? "  ·  jogo " + versaoJogo : "");
            using (var b = new SolidBrush(Desenho.Alfa(Tema.Discreto, 200)))
                g.DrawString(ver, Fontes.Texto(11), b, new RectangleF(btPrincipal.Area.X, btPrincipal.Area.Bottom + 12, btPrincipal.Area.Width, 18), fmtC);
        }

        // --- desenho dos elementos ---

        void DesenharBotaoPrincipal(Graphics g, Elemento el)
        {
            var r = el.Area;
            bool ativo = el.Habilitado;
            if (ativo)
                using (var halo = new GraphicsPath())
                {
                    var rh = RectangleF.Inflate(r, 18, 16);
                    halo.AddEllipse(rh);
                    using (var pb = new PathGradientBrush(halo) { CenterColor = Desenho.Alfa(Tema.Ouro, el.Sobre ? 95 : 55), SurroundColors = new[] { Color.Transparent } })
                        g.FillPath(pb, halo);
                }
            using (var p = Desenho.Arredondado(r, 6))
            {
                if (ativo)
                {
                    float brilho = el.Pressionado ? -0.10f : el.Sobre ? 0.14f : 0f;
                    using (var b = Desenho.OuroMetal(r, brilho)) g.FillPath(b, p);
                    using (var b = new LinearGradientBrush(new RectangleF(r.X, r.Y, r.Width, r.Height / 2), Color.FromArgb(60, 255, 255, 255), Color.Transparent, 90f))
                        g.FillRectangle(b, r.X + 2, r.Y + 1, r.Width - 4, r.Height / 2 - 1);
                    using (var c = new Pen(Color.FromArgb(140, 255, 240, 205), 1f)) g.DrawPath(c, p);
                }
                else
                {
                    using (var b = new SolidBrush(Color.FromArgb(220, 21, 30, 59))) g.FillPath(b, p);
                    using (var c = new Pen(Desenho.Alfa(Tema.Ouro, 70), 1f)) g.DrawPath(c, p);
                }
            }
            var f = Fontes.Titulo(el.Texto.Length > 10 ? 17 : 23);
            float esp = el.Texto.Length > 10 ? 1.2f : 3f;
            float tw = Desenho.LarguraEspacada(g, el.Texto, f, esp);
            float th = g.MeasureString("V", f, 200, StringFormat.GenericTypographic).Height;
            using (var b = new SolidBrush(ativo ? Tema.TextoBotao : Tema.Discreto))
                Desenho.TextoEspacado(g, el.Texto, f, b, r.X + (r.Width - tw) / 2, r.Y + (r.Height - th) / 2 + 1, esp);
        }

        void DesenharLink(Graphics g, Elemento el)
        {
            var cor = el.Sobre ? Tema.OuroClaro : Tema.Secundario;
            using (var b = new SolidBrush(cor))
                g.DrawString(el.Texto, Fontes.Forte(13), b, el.Area.X + 6, el.Area.Y + 4, StringFormat.GenericTypographic);
            if (el.Sobre)
                using (var b = new SolidBrush(Desenho.Alfa(Tema.Ouro, 200)))
                    g.FillRectangle(b, el.Area.X + 6, el.Area.Bottom - 3, el.Area.Width - 12, 1);
        }

        void DesenharLinkPequeno(Graphics g, Elemento el)
        {
            var cor = !el.Habilitado ? Desenho.Alfa(Tema.Discreto, 110) : el.Sobre ? Tema.OuroClaro : Tema.Secundario;
            var fmt = new StringFormat(StringFormat.GenericTypographic) { LineAlignment = StringAlignment.Center };
            if (el == lnkAlterar) fmt.Alignment = StringAlignment.Center;
            using (var b = new SolidBrush(cor))
                g.DrawString(el.Texto, Fontes.Forte(12.5f), b, el == lnkAlterar ? el.Area : new RectangleF(el.Area.X + 4, el.Area.Y, el.Area.Width, el.Area.Height), fmt);
            if (el == lnkAlterar)
                using (var p = Desenho.Arredondado(RectangleF.Inflate(el.Area, -1, -1), 6))
                using (var c = new Pen(Desenho.Alfa(Tema.Ouro, el.Sobre ? 200 : 110), 1f)) g.DrawPath(c, p);
        }

        void DesenharFechar(Graphics g, Elemento el)
        {
            if (el.Sobre) using (var p = Desenho.Arredondado(el.Area, 6)) using (var b = new SolidBrush(Color.FromArgb(170, 190, 60, 70))) g.FillPath(b, p);
            float cx = el.Area.X + el.Area.Width / 2, cy = el.Area.Y + el.Area.Height / 2, d = 5.5f;
            using (var c = new Pen(el.Sobre ? Color.White : Tema.Secundario, 1.5f) { StartCap = LineCap.Round, EndCap = LineCap.Round })
            {
                g.DrawLine(c, cx - d, cy - d, cx + d, cy + d);
                g.DrawLine(c, cx - d, cy + d, cx + d, cy - d);
            }
        }

        void DesenharMinimizar(Graphics g, Elemento el)
        {
            if (el.Sobre) using (var p = Desenho.Arredondado(el.Area, 6)) using (var b = new SolidBrush(Color.FromArgb(50, 255, 255, 255))) g.FillPath(b, p);
            float cx = el.Area.X + el.Area.Width / 2, cy = el.Area.Y + el.Area.Height / 2;
            using (var c = new Pen(el.Sobre ? Color.White : Tema.Secundario, 1.5f) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                g.DrawLine(c, cx - 6, cy + 1, cx + 6, cy + 1);
        }

        // ------------------------------------------------------------------ fluxo

        void Status(string s, Color? cor = null)
        {
            status = s;
            corStatus = cor ?? Tema.Texto;
            Log(s);
            Invalidar(AreaInferior);
        }

        void Principal(string texto, bool habilitado)
        {
            btPrincipal.Texto = texto;
            btPrincipal.Habilitado = habilitado;
            Invalidar(btPrincipal.Area);
        }

        async Task ComecarAsync()
        {
            if (modo == Modo.Instalar) await PrepararInstalacaoAsync();
            else await IniciarAsync(false);
        }

        void CliquePrincipal()
        {
            if (modo == Modo.Instalar) { Instalar(); return; }
            if (JogoPresente() && !ocupado) { Jogar(); return; }
            if (!ocupado) { var _ = IniciarAsync(false); }
        }

        async Task PrepararInstalacaoAsync()
        {
            ocupado = true; mostrarBarra = false; detalhe = "";
            Principal("INSTALAR", false);
            AtualizarElementos();
            Status("Conectando ao servidor...");
            cancelamento = new CancellationTokenSource();
            try
            {
                manifesto = await atualizador.ObterManifestoAsync(cancelamento.Token);
                versaoJogo = manifesto.Versao;
                Status("Pronto para instalar.");
                Principal("INSTALAR", true);
                if (!string.IsNullOrEmpty(opcoes.InstalarEm)) { pastaInstalar = opcoes.InstalarEm; ocupado = false; Instalar(); return; }
            }
            catch (Exception ex)
            {
                Log("Falha ao obter o manifesto: " + ex.Message);
                Status(ex is ErroAssinatura ? "Download recusado por segurança: o servidor não tem uma assinatura válida." : "Não consegui falar com o servidor do Velaris. Confira a internet.", Tema.Erro);
                detalhe = ex.Message;
                Principal("TENTAR DE NOVO", true);
                modo = Modo.Instalar;
                btPrincipal.Clique = async () => { btPrincipal.Clique = () => CliquePrincipal(); await PrepararInstalacaoAsync(); };
            }
            finally { ocupado = false; AtualizarElementos(); }
        }

        void EscolherPasta()
        {
            using (var d = new FolderBrowserDialog { Description = "Escolha onde instalar o Velaris (uma pasta vazia, fora de Arquivos de Programas).", ShowNewFolderButton = true })
            {
                try { d.SelectedPath = Directory.Exists(pastaInstalar) ? pastaInstalar : Path.GetDirectoryName(pastaInstalar); } catch { }
                if (d.ShowDialog(this) != DialogResult.OK) return;
                var p = d.SelectedPath;
                // escolheu um disco ou uma pasta com outras coisas: instala numa subpasta Velaris
                if (Path.GetPathRoot(p).Equals(p, StringComparison.OrdinalIgnoreCase) || (Instalacao.ProblemaNaPasta(p) != null && !Instalacao.TemJogo(p)))
                    p = Path.Combine(p, "Velaris");
                pastaInstalar = p;
                problemaInstalar = Instalacao.ProblemaNaPasta(p);
                Invalidar(CartaoNoticias);
            }
        }

        void Instalar()
        {
            problemaInstalar = Instalacao.ProblemaNaPasta(pastaInstalar);
            if (problemaInstalar == null && manifesto != null && !Instalacao.TemJogo(pastaInstalar))
            {
                long livre = Instalacao.EspacoLivre(pastaInstalar);
                if (livre >= 0 && livre < manifesto.TamanhoTotal + (1L << 30))
                    problemaInstalar = "Não cabe nesse disco: precisa de " + FormatarBytes(manifesto.TamanhoTotal + (1L << 30)) + " livres.";
            }
            if (problemaInstalar != null) { Invalidar(CartaoNoticias); return; }

            string exe;
            try
            {
                exe = Instalacao.Preparar(pastaInstalar, Application.ExecutablePath, !opcoes.SemAtalhos, Log);
                var srv = Path.Combine(raiz, "velaris_servidor.txt");   // só existe em testes
                if (File.Exists(srv)) File.Copy(srv, Path.Combine(Path.GetDirectoryName(exe), "velaris_servidor.txt"), true);
            }
            catch (Exception ex)
            {
                problemaInstalar = "Não consegui usar essa pasta: " + ex.Message;
                Invalidar(CartaoNoticias);
                return;
            }

            if (!string.Equals(Path.GetFullPath(exe), Path.GetFullPath(Application.ExecutablePath), StringComparison.OrdinalIgnoreCase))
            {
                Log("Abrindo o launcher instalado: " + exe);
                Process.Start(new ProcessStartInfo { FileName = exe, Arguments = opcoes.ArgumentosRepassados(), WorkingDirectory = Path.GetDirectoryName(exe), UseShellExecute = false });
                fechandoSemPerguntar = true;
                Close();
                return;
            }
            // já estava na pasta certa: segue aqui mesmo
            modo = Modo.Normal;
            arquivoLog = Path.Combine(raiz, "velaris_launcher.log");
            var _ = IniciarAsync(false);
        }

        async Task IniciarAsync(bool verificacaoCompleta)
        {
            if (ocupado) return;
            ocupado = true; baixando = false; mostrarBarra = false; detalhe = "";
            Principal(JogoPresente() ? "JOGAR" : "INSTALANDO", false);
            AtualizarElementos();
            cancelamento = new CancellationTokenSource();
            var ct = cancelamento.Token;
            var r = new ResultadoAtualizacao();
            bool primeira = !JogoPresente();

            try
            {
                if (!PastaGravavel())
                {
                    Status("Sem permissão para gravar na pasta do jogo.", Tema.Erro);
                    detalhe = "Mova a pasta para fora de \"Arquivos de Programas\" (por exemplo, " + Instalacao.PastaPadrao + ").";
                    Principal("JOGAR", JogoPresente());
                    return;
                }

                Status("Conectando ao servidor de atualização...");
                Manifesto m;
                try
                {
                    m = await atualizador.ObterManifestoAsync(ct);
                }
                catch (Exception ex) when (!(ex is OperationCanceledException))
                {
                    Log("Falha ao obter o manifesto: " + ex.Message);
                    if (ex is ErroAssinatura)
                        Status("Atualização recusada por segurança: o servidor não tem uma assinatura válida.", Tema.Erro);
                    else
                        Status(JogoPresente() ? "Servidor de atualização indisponível. Dá para jogar com os arquivos atuais." : "Não consegui falar com o servidor do Velaris. Confira a internet.", Tema.Alerta);
                    detalhe = ex.Message;
                    Principal(JogoPresente() ? "JOGAR" : "TENTAR DE NOVO", true);
                    if (!noticiasCarregadas) { noticiasCarregadas = true; noticias = new List<Noticia> { new Noticia { Titulo = "Bem-vindo ao Velaris!", Corpo = "Não foi possível carregar as notícias agora." } }; }
                    if (opcoes.Sair) Close();
                    return;
                }
                manifesto = m;
                versaoJogo = m.Versao;
                r.Versao = m.Versao;
                var tarefaNoticias = CarregarNoticiasAsync(ct);

                if (JogoAberto())
                {
                    Status("O jogo está aberto. Feche-o para atualizar e clique em \"Verificar arquivos\".", Tema.Alerta);
                    Principal("JOGAR", true);
                    return;
                }

                if (await atualizador.AtualizarLauncherAsync(m, Application.ExecutablePath, opcoes.ArgumentosRepassados(), ct))
                {
                    Status("Launcher atualizado; reabrindo...");
                    await Task.Delay(400);
                    fechandoSemPerguntar = true;
                    Close();
                    return;
                }

                mostrarBarra = true;
                Status(primeira ? "Preparando a instalação..." : "Verificando os arquivos do jogo...");
                string exeRel = Path.GetFileName(Application.ExecutablePath);
                var pendentes = await Task.Run(() => atualizador.VerificarArquivos(m, verificacaoCompleta, exeRel, estado, ct), ct);

                if (pendentes.Count > 0)
                {
                    long falta = atualizador.BytesAFazer(pendentes);
                    long livre = Instalacao.EspacoLivre(raiz);
                    if (livre >= 0 && livre < falta + (256L << 20))
                    {
                        Status("Espaço insuficiente no disco " + Path.GetPathRoot(raiz) + ": faltam " + FormatarBytes(falta + (256L << 20) - livre) + ".", Tema.Erro);
                        detalhe = "Libere espaço e clique em \"Verificar arquivos\".";
                        Principal(JogoPresente() ? "JOGAR" : "TENTAR DE NOVO", true);
                        return;
                    }
                    long total = 0; foreach (var p in pendentes) total += p.Tamanho;
                    baixando = true;
                    Status(primeira ? "Baixando o Velaris (" + FormatarBytes(total) + ")..." : "Baixando a atualização: " + pendentes.Count + " arquivo(s), " + FormatarBytes(total) + "...");
                    await atualizador.BaixarPendentesAsync(pendentes, estado, ct, r);
                    baixando = false;
                }
                atualizador.RemoverObsoletos(m, r);

                estado.Iniciar("", 1, 0); estado.Definir(1);
                if (r.ArquivosBaixados == 0 && r.ArquivosRemovidos == 0)
                    Status("Tudo pronto. Bom jogo!", Tema.Sucesso);
                else
                    Status((primeira ? "Instalação concluída" : "Atualização concluída") + ": " + r.ArquivosBaixados + " arquivo(s), " + FormatarBytes(r.BytesBaixados) + ". Bom jogo!", Tema.Sucesso);
                detalhe = "Versão " + m.Versao + ".";
                Principal("JOGAR", true);
                await tarefaNoticias;
                if (opcoes.Jogar) { Jogar(); return; }
                if (opcoes.Sair) { Log("Encerrando (/sair)."); fechandoSemPerguntar = true; Close(); }
            }
            catch (OperationCanceledException)
            {
                Status("Pausado.");
            }
            catch (ArquivoEmUsoException ex)
            {
                Log("Erro: " + ex);
                Status("Não consegui trocar um arquivo do jogo.", Tema.Erro);
                detalhe = ex.Message;
                Principal(JogoPresente() ? "JOGAR" : "TENTAR DE NOVO", true);
            }
            catch (Exception ex)
            {
                Log("Erro: " + ex);
                Status("A atualização parou: " + ex.Message, Tema.Erro);
                detalhe = "Clique em \"" + (JogoPresente() ? "Verificar arquivos" : "Tentar de novo") + "\" para continuar de onde parou.";
                Principal(JogoPresente() ? "JOGAR" : "TENTAR DE NOVO", true);
                if (opcoes.Sair) { fechandoSemPerguntar = true; Close(); }
            }
            finally
            {
                ocupado = false; baixando = false;
                AtualizarElementos();
                Invalidate();
            }
        }

        async Task CarregarNoticiasAsync(CancellationToken ct)
        {
            if (noticiasCarregadas) return;
            try { noticias = Noticia.Ler(await atualizador.BaixarTextoAsync("noticias.txt", ct)); }
            catch (Exception ex) { Log("Notícias: " + ex.Message); noticias = new List<Noticia> { new Noticia { Titulo = "Bem-vindo ao Velaris!" } }; }
            noticiasCarregadas = true;
            rolagem = 0;
            Invalidar(CartaoNoticias);
        }

        string TextoProgresso(EstadoProgresso p)
        {
            var sb = new StringBuilder();
            sb.Append(FormatarBytes(p.BytesFeitos)).Append(" de ").Append(FormatarBytes(p.BytesTotal));
            if (p.Fase == "Baixando")
            {
                double v = p.BytesPorSegundo;
                if (v > 0)
                {
                    sb.Append("  ·  ").Append(FormatarBytes((long)v)).Append("/s");
                    long restante = p.BytesTotal - p.BytesFeitos;
                    if (restante > 0) sb.Append("  ·  faltam ").Append(FormatarTempo(restante / v));
                }
                sb.Append("  ·  ").Append(p.ArquivosFeitos.ToString("N0", CultureInfo.GetCultureInfo("pt-BR"))).Append(" de ").Append(p.ArquivosTotal.ToString("N0", CultureInfo.GetCultureInfo("pt-BR"))).Append(" arquivos");
            }
            else if (!string.IsNullOrEmpty(p.Detalhe)) sb.Append("  ·  ").Append(p.Detalhe);
            return sb.ToString();
        }

        bool JogoPresente() { return File.Exists(Path.Combine(raiz, "element", "ELEMENTCLIENT.EXE")); }

        void Jogar()
        {
            string exe = Path.Combine(raiz, "element", "ELEMENTCLIENT.EXE");
            if (!File.Exists(exe))
            {
                MessageBox.Show(this, "Não encontrei element\\ELEMENTCLIENT.EXE. Clique em \"Verificar arquivos\".", "Velaris", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }
            try
            {
                string extra = opcoes.ArgumentosDoJogo();
                Process.Start(new ProcessStartInfo { FileName = exe, Arguments = ArgumentosJogo + (extra.Length > 0 ? " " + extra : ""), WorkingDirectory = Path.GetDirectoryName(exe), UseShellExecute = false });
                Log("Jogo iniciado.");
                fechandoSemPerguntar = true;
                Close();
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "Não foi possível abrir o jogo: " + ex.Message, "Velaris", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        bool fechandoSemPerguntar;

        void AoFechar(object s, FormClosingEventArgs e)
        {
            if (baixando && !fechandoSemPerguntar)
            {
                var r = MessageBox.Show(this, "O download vai pausar e continua de onde parou quando você abrir o Velaris de novo.\n\nFechar agora?",
                    "Velaris", MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2);
                if (r != DialogResult.Yes) { e.Cancel = true; return; }
            }
            if (cancelamento != null) cancelamento.Cancel();
            relogio.Stop();
        }

        static bool JogoAberto()
        {
            try { return Process.GetProcessesByName("elementclient").Length > 0; } catch { return false; }
        }

        bool PastaGravavel()
        {
            try
            {
                var t = Path.Combine(raiz, "velaris_teste_" + Guid.NewGuid().ToString("N") + ".tmp");
                File.WriteAllText(t, "ok");
                File.Delete(t);
                return true;
            }
            catch { return false; }
        }

        void Abrir(string alvo)
        {
            try { Process.Start(new ProcessStartInfo { FileName = alvo, UseShellExecute = true }); }
            catch (Exception ex) { Log("Não abri " + alvo + ": " + ex.Message); }
        }

        /// <summary>Para testes: velaris_servidor.txt ao lado do exe troca o endereço do servidor.</summary>
        static string LerUrl(string pasta)
        {
            try
            {
                var f = Path.Combine(pasta, "velaris_servidor.txt");
                if (File.Exists(f))
                    foreach (var l in File.ReadAllLines(f))
                        if (l.Trim().Length > 0 && !l.TrimStart().StartsWith("#")) return l.Trim();
            }
            catch { }
            return UrlPadrao;
        }

        void Log(string s)
        {
            try
            {
                if (File.Exists(arquivoLog) && new FileInfo(arquivoLog).Length > 2 << 20) File.Delete(arquivoLog);
                File.AppendAllText(arquivoLog, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  " + s + "\r\n", Encoding.UTF8);
            }
            catch { }
        }

        public static string FormatarBytes(long b)
        {
            var pt = CultureInfo.GetCultureInfo("pt-BR");
            if (b < 0) b = 0;
            if (b >= 1L << 30) return (b / (double)(1L << 30)).ToString("0.0", pt) + " GB";
            if (b >= 1L << 20) return (b / (double)(1L << 20)).ToString("0.0", pt) + " MB";
            if (b >= 1L << 10) return (b / 1024.0).ToString("0", pt) + " KB";
            return b + " B";
        }

        static string FormatarTempo(double s)
        {
            if (s < 60) return ((int)Math.Max(1, s)) + " s";
            if (s < 3600) return ((int)(s / 60)) + " min";
            return ((int)(s / 3600)) + " h " + ((int)((s % 3600) / 60)).ToString("00") + " min";
        }
    }
}
