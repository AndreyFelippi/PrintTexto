// Atualizador.cs - atualizacao automatica pelo GitHub Releases.
// Cada computador baixa https://github.com/<Repo>/releases/latest/download/PrintTexto.exe,
// le a versao de dentro do arquivo baixado e, se for maior que a instalada, troca o .exe e reinicia.
// Para publicar uma versao nova: aumente o AssemblyVersion em PrintTexto.cs, compile e crie um
// Release no GitHub anexando o PrintTexto.exe (veja LEIA-ME.md).
using System;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows.Forms;

static class Atualizador
{
    // Repositorio PUBLICO no GitHub, no formato "usuario/repositorio"
    public const string Repo = "AndreyFelippi/PrintTexto";

    static string Url
    {
        get
        {
            // so para testes: aponta para outro endereco/arquivo
            string teste = Environment.GetEnvironmentVariable("PRINTTEXTO_URL_TESTE");
            if (!string.IsNullOrEmpty(teste)) return teste;
            return "https://github.com/" + Repo + "/releases/latest/download/PrintTexto.exe";
        }
    }

    public static Version Atual { get { return Assembly.GetExecutingAssembly().GetName().Version; } }

    public static string VersaoTexto(Version v) { return v.Major + "." + v.Minor + "." + v.Build; }

    public static bool Configurado { get { return !Repo.StartsWith("USUARIO/"); } }

    public enum Resultado { SemNovidade, Atualizou, Erro }

    // Baixa a ultima versao publicada. Se for mais nova, prepara a troca e devolve Atualizou
    // (quem chamou deve encerrar o programa logo em seguida).
    public static Task<Resultado> Verificar(Action<string> erro)
    {
        string exe = Application.ExecutablePath;
        return Task.Run(() =>
        {
            if (!Configurado) return Resultado.SemNovidade;
            string pasta = Path.GetDirectoryName(exe);
            string baixado = Path.Combine(pasta, "PrintTexto.novo");
            try
            {
                ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
                using (var wc = new WebClient())
                {
                    wc.Headers[HttpRequestHeader.UserAgent] = "PrintTexto-Atualizador";
                    string url = Url;
                    wc.DownloadFile(url.StartsWith("http") ? url + "?t=" + DateTime.UtcNow.Ticks : url, baixado);
                }

                // Confere se o arquivo e' mesmo um PrintTexto valido e mais novo
                Version nova;
                try
                {
                    var nome = AssemblyName.GetAssemblyName(baixado);
                    if (!string.Equals(nome.Name, "PrintTexto", StringComparison.OrdinalIgnoreCase))
                        throw new Exception("arquivo baixado não é o PrintTexto");
                    nova = nome.Version;
                }
                catch (Exception ex) { throw new Exception("Download inválido (" + ex.Message + ")."); }

                if (nova <= Atual) { File.Delete(baixado); return Resultado.SemNovidade; }

                // O Windows permite renomear um .exe em uso: o atual vira .old e o novo assume o lugar
                string velho = exe + ".old";
                if (File.Exists(velho)) File.Delete(velho);
                File.Move(exe, velho);
                try { File.Move(baixado, exe); }
                catch { File.Move(velho, exe); throw; }

                Process.Start(exe, "--atualizado " + VersaoTexto(Atual));
                return Resultado.Atualizou;
            }
            catch (Exception ex)
            {
                try { if (File.Exists(baixado)) File.Delete(baixado); } catch { }
                if (erro != null) erro(Mensagem(ex));
                return Resultado.Erro;
            }
        });
    }

    static string Mensagem(Exception ex)
    {
        var w = ex as WebException;
        if (w != null)
        {
            var r = w.Response as HttpWebResponse;
            if (r != null && r.StatusCode == HttpStatusCode.NotFound)
                return "Nenhuma versão publicada no GitHub (" + Repo + ").";
            if (r != null) return "O GitHub respondeu " + (int)r.StatusCode + " (" + Repo + ").";
            return "Sem conexão com o GitHub (" + w.Status + ": " + w.Message + ").";
        }
        return ex.Message;
    }

    // Apaga a copia antiga que sobrou da ultima atualizacao
    public static void Limpar()
    {
        try { var velho = Application.ExecutablePath + ".old"; if (File.Exists(velho)) File.Delete(velho); } catch { }
    }
}
