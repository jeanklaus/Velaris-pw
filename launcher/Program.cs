using System;
using System.Collections.Generic;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace Velaris
{
    /// <summary>
    /// Argumentos:
    ///   /jogar   abre o jogo sozinho quando a atualização termina
    ///   /sair    fecha o launcher sozinho ao terminar (testes)
    ///   /instalar=PASTA  instala nessa pasta sem mostrar a escolha (instalação automática)
    ///   /sematalhos      não cria atalhos (testes)
    ///   qualquer outro (ex.: user:conta pwd:senha role:Nome) é repassado ao jogo
    /// </summary>
    public class Opcoes
    {
        public bool Jogar, Sair, SemAtalhos;
        public string InstalarEm;
        readonly List<string> doJogo = new List<string>();

        public static Opcoes Ler(string[] args)
        {
            var o = new Opcoes();
            foreach (var a in args)
            {
                var t = a.Trim();
                if (t.StartsWith("/"))
                {
                    var n = t.TrimStart('/').ToLowerInvariant();
                    if (n == "jogar") o.Jogar = true;
                    else if (n == "sair") o.Sair = true;
                    else if (n == "sematalhos") o.SemAtalhos = true;
                    else if (n.StartsWith("instalar=")) o.InstalarEm = t.Substring(t.IndexOf('=') + 1).Trim('"');
                }
                else if (t.Length > 0) o.doJogo.Add(t);
            }
            return o;
        }

        static string Aspas(string s) { return s.IndexOf(' ') >= 0 ? "\"" + s + "\"" : s; }

        public string ArgumentosDoJogo() { return string.Join(" ", doJogo.ConvertAll(Aspas)); }

        public string ArgumentosRepassados()
        {
            var l = new List<string>();
            if (Jogar) l.Add("/jogar");
            if (Sair) l.Add("/sair");
            if (SemAtalhos) l.Add("/sematalhos");
            l.AddRange(doJogo.ConvertAll(Aspas));
            return string.Join(" ", l);
        }
    }

    static class Program
    {
        [STAThread]
        static void Main(string[] args)
        {
            // TLS 1.2/1.3 para o https do site; vários downloads ao mesmo tempo no mesmo servidor
            try { ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12 | (SecurityProtocolType)12288; }
            catch { ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12; }
            ServicePointManager.DefaultConnectionLimit = 32;
            ServicePointManager.Expect100Continue = false;

            // um launcher por pasta
            string pasta = AppDomain.CurrentDomain.BaseDirectory.TrimEnd('\\', '/').ToLowerInvariant();
            string nome;
            using (var sha = SHA1.Create()) nome = @"Local\VelarisLauncher_" + BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(pasta))).Replace("-", "");
            bool novo;
            using (var trava = new Mutex(true, nome, out novo))
            {
                if (!novo)
                {
                    // pode ser a troca do próprio launcher: espera um pouco o anterior fechar
                    bool livre;
                    try { livre = trava.WaitOne(TimeSpan.FromSeconds(8)); }
                    catch (AbandonedMutexException) { livre = true; }   // o anterior fechou sem soltar
                    if (!livre)
                    {
                        MessageBox.Show("O Velaris já está aberto.", "Velaris", MessageBoxButtons.OK, MessageBoxIcon.Information);
                        return;
                    }
                }
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                Application.Run(new JanelaPrincipal(Opcoes.Ler(args)));
                try { trava.ReleaseMutex(); } catch { }
            }
        }
    }
}
