using System;
using System.IO;
using System.Reflection;

namespace Velaris
{
    /// <summary>Primeira instalação: pasta, espaço livre, cópia do launcher e atalhos.</summary>
    static class Instalacao
    {
        public const string PastaPadrao = @"C:\Velaris";
        public const string NomeExe = "Velaris.exe";

        /// <summary>Esta pasta já tem o jogo (ou parte dele)?</summary>
        public static bool TemJogo(string pasta)
        {
            return Directory.Exists(Path.Combine(pasta, "element")) || File.Exists(Path.Combine(pasta, "velaris_cache.txt"));
        }

        public static long EspacoLivre(string pasta)
        {
            try
            {
                var raiz = Path.GetPathRoot(Path.GetFullPath(pasta));
                return new DriveInfo(raiz).AvailableFreeSpace;
            }
            catch { return -1; }
        }

        /// <summary>Devolve null se a pasta serve; senão, o motivo.</summary>
        public static string ProblemaNaPasta(string pasta)
        {
            if (string.IsNullOrWhiteSpace(pasta)) return "Escolha uma pasta.";
            string cheia;
            try { cheia = Path.GetFullPath(pasta); } catch { return "Caminho inválido."; }
            if (!Path.IsPathRooted(cheia) || cheia.StartsWith(@"\\")) return "Escolha uma pasta num disco deste computador.";
            foreach (var pf in new[] { Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), Environment.GetFolderPath(Environment.SpecialFolder.Windows) })
                if (!string.IsNullOrEmpty(pf) && cheia.StartsWith(pf, StringComparison.OrdinalIgnoreCase))
                    return "Não instale dentro de \"" + pf + "\": o Windows bloqueia a gravação ali. Use, por exemplo, " + PastaPadrao + ".";
            if (Directory.Exists(cheia))
            {
                var itens = Directory.GetFileSystemEntries(cheia);
                if (itens.Length > 0 && !TemJogo(cheia))
                {
                    // aceita a pasta onde só está o próprio launcher
                    bool soLauncher = true;
                    foreach (var i in itens) if (!Path.GetFileName(i).StartsWith("Velaris", StringComparison.OrdinalIgnoreCase)) soLauncher = false;
                    if (!soLauncher) return "Essa pasta já tem outros arquivos. Escolha uma pasta vazia (ex.: " + Path.Combine(cheia, "Velaris") + ").";
                }
            }
            return null;
        }

        /// <summary>Cria a pasta, copia o launcher para lá com o nome certo e cria os atalhos. Devolve o caminho do exe instalado.</summary>
        public static string Preparar(string pasta, string exeAtual, bool atalhos, Action<string> log)
        {
            var cheia = Path.GetFullPath(pasta);
            Directory.CreateDirectory(cheia);
            var teste = Path.Combine(cheia, "velaris_teste.tmp");
            File.WriteAllText(teste, "ok");
            File.Delete(teste);

            var destino = Path.Combine(cheia, NomeExe);
            if (!string.Equals(Path.GetFullPath(exeAtual), destino, StringComparison.OrdinalIgnoreCase))
            {
                File.Copy(exeAtual, destino, true);
                log("Launcher copiado para " + destino);
            }
            // marca a pasta como instalação: o launcher copiado abre direto no modo de download
            var cache = Path.Combine(cheia, "velaris_cache.txt");
            if (!File.Exists(cache)) File.WriteAllText(cache, "");
            if (atalhos) CriarAtalhos(destino, log);
            return destino;
        }

        public static void CriarAtalhos(string exe, Action<string> log)
        {
            var locais = new[]
            {
                Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
                Environment.GetFolderPath(Environment.SpecialFolder.Programs)
            };
            foreach (var pasta in locais)
            {
                if (string.IsNullOrEmpty(pasta)) continue;
                try
                {
                    Directory.CreateDirectory(pasta);
                    Atalho(Path.Combine(pasta, "Velaris.lnk"), exe);
                    log("Atalho criado em " + pasta);
                }
                catch (Exception ex) { log("Não consegui criar o atalho em " + pasta + ": " + ex.Message); }
            }
        }

        /// <summary>Atalho .lnk pelo WScript.Shell (vem no Windows), sem depender de outras bibliotecas.</summary>
        static void Atalho(string lnk, string alvo)
        {
            var tipo = Type.GetTypeFromProgID("WScript.Shell");
            object shell = Activator.CreateInstance(tipo);
            try
            {
                object atalho = tipo.InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, shell, new object[] { lnk });
                var t = atalho.GetType();
                t.InvokeMember("TargetPath", BindingFlags.SetProperty, null, atalho, new object[] { alvo });
                t.InvokeMember("WorkingDirectory", BindingFlags.SetProperty, null, atalho, new object[] { Path.GetDirectoryName(alvo) });
                t.InvokeMember("IconLocation", BindingFlags.SetProperty, null, atalho, new object[] { alvo + ",0" });
                t.InvokeMember("Description", BindingFlags.SetProperty, null, atalho, new object[] { "Velaris - Perfect World" });
                t.InvokeMember("Save", BindingFlags.InvokeMethod, null, atalho, null);
                System.Runtime.InteropServices.Marshal.FinalReleaseComObject(atalho);
            }
            finally { System.Runtime.InteropServices.Marshal.FinalReleaseComObject(shell); }
        }
    }
}
