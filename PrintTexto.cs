// PrintTexto - fica na bandeja do Windows; com um atalho de teclado você seleciona
// uma area da tela, o texto e lido (OCR do Windows) e copiado para o CTRL+V.
using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using Windows.Foundation;
using Point = System.Drawing.Point;
using Size = System.Drawing.Size;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Win32;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using Windows.Storage.Streams;

[assembly: AssemblyTitle("PrintTexto")]
[assembly: AssemblyProduct("PrintTexto")]
// AUMENTE ESTE NUMERO A CADA VERSAO PUBLICADA (o atualizador compara por ele)
[assembly: AssemblyVersion("2.1.1.0")]
[assembly: AssemblyFileVersion("2.1.1.0")]

static class Program
{
    [DllImport("user32.dll")] static extern bool SetProcessDPIAware();

    [STAThread]
    static int Main(string[] args)
    {
        SetProcessDPIAware();

        // Modo de teste: PrintTexto.exe --ocr entrada.png saida.txt
        if (args.Length == 3 && args[0] == "--ocr")
        {
            using (var bmp = new Bitmap(args[1]))
                File.WriteAllText(args[2], Ocr.Ler(bmp, false).Result, System.Text.Encoding.UTF8);
            File.WriteAllText(args[2] + ".diag", Ocr.Diagnostico, System.Text.Encoding.UTF8);
            return 0;
        }
        // Teste do atualizador: PrintTexto.exe --testar-atualizacao saida.txt
        if (args.Length == 2 && args[0] == "--testar-atualizacao")
        {
            string erro = null;
            var r = Atualizador.Verificar(m => erro = m).Result;
            File.WriteAllText(args[1], r + " " + (erro ?? "") + " (versao " + Atualizador.VersaoTexto(Atualizador.Atual) + ")");
            return 0;
        }
        if (args.Length == 3 && args[0] == "--regras")
        {
            File.WriteAllText(args[2], Ocr.TestarRegras(args[1]), System.Text.Encoding.UTF8);
            return 0;
        }
        // Diagnostico do corretor: PrintTexto.exe --ort "texto" saida.txt
        if (args.Length == 3 && args[0] == "--ort")
        {
            var o = Ortografia.Criar();
            var sb = new System.Text.StringBuilder(o == null ? "SEM CORRETOR pt-BR\r\n" : "");
            if (o != null)
                foreach (var e in o.Verificar(args[1]))
                {
                    string w = args[1].Substring(e.Inicio, e.Tam);
                    sb.AppendLine(w + " acao=" + e.Acao + " troca=" + e.Troca + " sug=" + string.Join(",", o.Sugerir(w)));
                }
            foreach (char c in args[1]) if (c > 127) sb.Append(string.Format("[{0} U+{1:X4}]", c, (int)c));
            File.WriteAllText(args[2], sb.ToString(), System.Text.Encoding.UTF8);
            return 0;
        }
        // Teste do Claude: PrintTexto.exe --claude entrada.png saida.txt
        if (args.Length == 3 && args[0] == "--claude")
        {
            string saida;
            try { using (var bmp = new Bitmap(args[1])) saida = ClaudeOcr.Ler(bmp, false).Result; }
            catch (Exception ex) { saida = "ERRO: " + (ex.InnerException ?? ex).Message; }
            File.WriteAllText(args[2], saida, System.Text.Encoding.UTF8);
            return 0;
        }

        if (args.Length == 0 && Instalar()) return 0;

        // Reiniciado pelo atualizador: espera a versao antiga fechar
        string versaoAnterior = (args.Length == 2 && args[0] == "--atualizado") ? args[1] : null;

        bool novo;
        using (var mutex = new Mutex(true, "PrintTexto_InstanciaUnica", out novo))
        {
            if (!novo && versaoAnterior != null)
            {
                try { novo = mutex.WaitOne(20000); }
                catch (AbandonedMutexException) { novo = true; }
            }
            if (!novo)
            {
                if (versaoAnterior == null)
                    MessageBox.Show("O PrintTexto já está aberto (veja o ícone perto do relógio).", "PrintTexto");
                return 0;
            }
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new AppBandeja(versaoAnterior));
        }
        return 0;
    }

    public static string PastaInstalacao
    {
        get
        {
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                @"Programs\PrintTexto");
        }
    }

    // Se o exe foi aberto de outro lugar: copia para a pasta fixa, liga o "iniciar com o
    // Windows", abre a copia instalada e encerra este. Retorna true se este processo deve sair.
    static bool Instalar()
    {
        string atual = Path.GetFullPath(Application.ExecutablePath);
        string destino = Path.Combine(PastaInstalacao, "PrintTexto.exe");
        if (string.Equals(atual, destino, StringComparison.OrdinalIgnoreCase)) return false;

        try
        {
            // fecha uma versao antiga em execucao para poder atualizar
            foreach (var p in System.Diagnostics.Process.GetProcessesByName("PrintTexto"))
            {
                if (p.Id == System.Diagnostics.Process.GetCurrentProcess().Id) continue;
                try { p.Kill(); p.WaitForExit(3000); } catch { }
            }
            Directory.CreateDirectory(PastaInstalacao);
            File.Copy(atual, destino, true);
            AppBandeja.DefinirIniciar(destino, true);
            System.Diagnostics.Process.Start(destino);
            return true;
        }
        catch (Exception ex)
        {
            MessageBox.Show("Não foi possível instalar em " + PastaInstalacao + ":\n" + ex.Message +
                "\n\nO PrintTexto vai abrir mesmo assim, a partir deste local.", "PrintTexto");
            return false;
        }
    }
}

// ---------------------------------------------------------------- Leitura com o Claude (API)
static class ClaudeOcr
{
    const string Modelo = "claude-opus-5-5";
    const string Url = "https://api.anthropic.com/v1/messages";

    static string Pasta
    {
        get
        {
            string p = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "PrintTexto");
            Directory.CreateDirectory(p);
            return p;
        }
    }

    // A chave fica criptografada com a conta do Windows (DPAPI): so este usuario neste PC consegue ler.
    public static string Chave
    {
        get
        {
            try
            {
                string f = Path.Combine(Pasta, "chave.bin");
                if (!File.Exists(f)) return null;
                var dados = System.Security.Cryptography.ProtectedData.Unprotect(File.ReadAllBytes(f), null,
                    System.Security.Cryptography.DataProtectionScope.CurrentUser);
                return System.Text.Encoding.UTF8.GetString(dados);
            }
            catch { return null; }
        }
        set
        {
            string f = Path.Combine(Pasta, "chave.bin");
            if (string.IsNullOrWhiteSpace(value)) { if (File.Exists(f)) File.Delete(f); return; }
            var dados = System.Security.Cryptography.ProtectedData.Protect(System.Text.Encoding.UTF8.GetBytes(value.Trim()), null,
                System.Security.Cryptography.DataProtectionScope.CurrentUser);
            File.WriteAllBytes(f, dados);
        }
    }

    public static bool TemChave { get { return !string.IsNullOrEmpty(Chave); } }

    static string Instrucoes(bool manterQuebras)
    {
        return
            "Você é um transcritor de documentos (matrículas de imóveis, escrituras, memoriais, certidões). " +
            "Transcreva EXATAMENTE o texto visível na imagem, caractere por caractere, sem corrigir, resumir, traduzir, " +
            "completar ou comentar. Preserve acentos, cedilhas, pontuação, números, medidas, maiúsculas e minúsculas, " +
            "abreviações e símbolos (ex.: nº, §, ª, º, m², R$). Não use formatação Markdown. " +
            (manterQuebras
                ? "Mantenha as quebras de linha exatamente como aparecem na imagem. "
                : "Junte em um parágrafo contínuo as linhas quebradas apenas pela largura da coluna, e mantenha as quebras " +
                  "de parágrafo reais (títulos, itens, novos parágrafos). Se uma palavra foi separada com hífen no fim da " +
                  "linha, junte-a. ") +
            "Se algum trecho estiver cortado na borda da imagem ou ilegível, transcreva apenas o que é visível, sem inventar. " +
            "Responda somente com o texto transcrito, sem introdução nem observações.";
    }

    public static Task<string> Ler(Bitmap bmp, bool manterQuebras)
    {
        byte[] png;
        using (var ms = new MemoryStream()) { bmp.Save(ms, ImageFormat.Png); png = ms.ToArray(); }
        string tipo = "image/png";
        if (png.Length > 3500000) // limite de 5 MB da API (em base64); usa JPEG de alta qualidade
        {
            var enc = ImageCodecInfo.GetImageEncoders().First(c => c.FormatID == ImageFormat.Jpeg.Guid);
            var ps = new EncoderParameters(1);
            ps.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, 92L);
            using (var ms = new MemoryStream()) { bmp.Save(ms, enc, ps); png = ms.ToArray(); }
            tipo = "image/jpeg";
        }
        string b64 = Convert.ToBase64String(png);
        string chave = Chave;
        string instr = Instrucoes(manterQuebras);
        return Task.Run(() => Chamar(chave, b64, tipo, instr));
    }

    static string Chamar(string chave, string b64, string tipo, string instrucoes)
    {
        System.Net.ServicePointManager.SecurityProtocol |= System.Net.SecurityProtocolType.Tls12;
        var js = new System.Web.Script.Serialization.JavaScriptSerializer { MaxJsonLength = int.MaxValue };

        var corpo = new System.Collections.Generic.Dictionary<string, object>
        {
            { "model", Modelo },
            { "max_tokens", 16000 },
            { "output_config", new System.Collections.Generic.Dictionary<string, object> { { "effort", "low" } } },
            { "fallbacks", "default" },
            { "system", instrucoes },
            { "messages", new object[] {
                new System.Collections.Generic.Dictionary<string, object> {
                    { "role", "user" },
                    { "content", new object[] {
                        new System.Collections.Generic.Dictionary<string, object> {
                            { "type", "image" },
                            { "source", new System.Collections.Generic.Dictionary<string, object> {
                                { "type", "base64" }, { "media_type", tipo }, { "data", b64 } } }
                        },
                        new System.Collections.Generic.Dictionary<string, object> {
                            { "type", "text" }, { "text", "Transcreva o texto desta imagem." } }
                    } }
                } } }
        };
        byte[] dados = System.Text.Encoding.UTF8.GetBytes(js.Serialize(corpo));

        var req = (System.Net.HttpWebRequest)System.Net.WebRequest.Create(Url);
        req.Method = "POST";
        req.ContentType = "application/json";
        req.Headers["x-api-key"] = chave;
        req.Headers["anthropic-version"] = "2023-06-01";
        req.Headers["anthropic-beta"] = "server-side-fallback-2026-07-01";
        req.Timeout = 120000;
        req.ReadWriteTimeout = 120000;
        using (var s = req.GetRequestStream()) s.Write(dados, 0, dados.Length);

        string resposta;
        try
        {
            using (var r = (System.Net.HttpWebResponse)req.GetResponse())
            using (var sr = new StreamReader(r.GetResponseStream(), System.Text.Encoding.UTF8))
                resposta = sr.ReadToEnd();
        }
        catch (System.Net.WebException ex)
        {
            var r = ex.Response as System.Net.HttpWebResponse;
            if (r == null) throw new Exception("Sem conexão com a internet.");
            int codigo = (int)r.StatusCode;
            string msg = "";
            try
            {
                using (var sr = new StreamReader(r.GetResponseStream(), System.Text.Encoding.UTF8))
                {
                    var erro = js.Deserialize<System.Collections.Generic.Dictionary<string, object>>(sr.ReadToEnd());
                    msg = (string)((System.Collections.Generic.Dictionary<string, object>)erro["error"])["message"];
                }
            }
            catch { }
            if (codigo == 401) throw new Exception("Chave da API inválida. Verifique em Configurar Claude.");
            if (codigo == 402 || msg.IndexOf("credit", StringComparison.OrdinalIgnoreCase) >= 0)
                throw new Exception("Sem créditos na conta da API Anthropic.");
            if (codigo == 429 || codigo == 529 || codigo >= 500) throw new Exception("Serviço do Claude ocupado (" + codigo + ").");
            throw new Exception("Erro " + codigo + ": " + msg);
        }

        var json = js.Deserialize<System.Collections.Generic.Dictionary<string, object>>(resposta);
        object motivo;
        if (json.TryGetValue("stop_reason", out motivo) && "refusal".Equals(motivo))
            throw new Exception("O Claude recusou esta imagem.");

        var sb = new System.Text.StringBuilder();
        foreach (var item in (System.Collections.IEnumerable)json["content"])
        {
            var bloco = (System.Collections.Generic.Dictionary<string, object>)item;
            if ("text".Equals(bloco["type"])) sb.Append((string)bloco["text"]);
        }
        return sb.ToString().Trim();
    }
}

// ---------------------------------------------------------------- Atalho (configuracao)
class Atalho
{
    public Keys Tecla = Keys.PrintScreen;
    public Keys Mods = Keys.Control;

    static string Arquivo
    {
        get
        {
            string p = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "PrintTexto");
            Directory.CreateDirectory(p);
            return Path.Combine(p, "atalho.txt");
        }
    }

    public static Atalho Carregar()
    {
        var a = new Atalho();
        try
        {
            var partes = File.ReadAllText(Arquivo).Trim().Split('|');
            a.Mods = (Keys)int.Parse(partes[0]);
            a.Tecla = (Keys)int.Parse(partes[1]);
        }
        catch { }
        return a;
    }

    public void Salvar() { File.WriteAllText(Arquivo, (int)Mods + "|" + (int)Tecla); }

    public override string ToString()
    {
        string s = "";
        if ((Mods & Keys.Control) != 0) s += "Ctrl + ";
        if ((Mods & Keys.Shift) != 0) s += "Shift + ";
        if ((Mods & Keys.Alt) != 0) s += "Alt + ";
        return s + NomeTecla(Tecla);
    }

    static string NomeTecla(Keys k)
    {
        switch (k)
        {
            case Keys.PrintScreen: return "Print Screen";
            case Keys.Oemtilde: return "'";
            default:
                if (k >= Keys.D0 && k <= Keys.D9) return ((int)k - (int)Keys.D0).ToString();
                return k.ToString();
        }
    }
}

static class Opcoes
{
    static string Arquivo
    {
        get
        {
            string p = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "PrintTexto");
            Directory.CreateDirectory(p);
            return Path.Combine(p, "manter_quebras.txt");
        }
    }

    public static bool ManterQuebras
    {
        get { return File.Exists(Arquivo); }
        set { if (value) File.WriteAllText(Arquivo, "1"); else if (File.Exists(Arquivo)) File.Delete(Arquivo); }
    }
}

class JanelaChave : Form
{
    readonly TextBox caixa = new TextBox();

    public JanelaChave()
    {
        Text = "PrintTexto - Configurar Claude";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size(460, 220);
        Font = new Font("Segoe UI", 9.5f);
        TopMost = true;
        Icon = AppBandeja.Icone;

        var lbl = new Label
        {
            Text = "Com o Claude a leitura fica muito mais precisa (acentos, nº, medidas, layout).\n" +
                   "Cole abaixo sua chave da API Anthropic (começa com sk-ant-).\n" +
                   "Sem chave, o PrintTexto usa o OCR do Windows.",
            Location = new Point(14, 12), AutoSize = true
        };
        var link = new LinkLabel
        {
            Text = "Criar uma chave em console.anthropic.com",
            Location = new Point(14, 76), AutoSize = true
        };
        link.LinkClicked += (s, e) => System.Diagnostics.Process.Start("https://console.anthropic.com/settings/keys");

        caixa.Location = new Point(16, 106);
        caixa.Width = 428;
        caixa.UseSystemPasswordChar = true;
        caixa.Text = ClaudeOcr.Chave ?? "";

        var mostrar = new CheckBox { Text = "Mostrar chave", Location = new Point(16, 136), AutoSize = true };
        mostrar.CheckedChanged += (s, e) => caixa.UseSystemPasswordChar = !mostrar.Checked;

        var salvar = new Button { Text = "Salvar", Location = new Point(196, 176), Width = 80 };
        salvar.Click += (s, e) => { ClaudeOcr.Chave = caixa.Text; DialogResult = DialogResult.OK; Close(); };
        var remover = new Button { Text = "Remover", Location = new Point(284, 176), Width = 80 };
        remover.Click += (s, e) => { ClaudeOcr.Chave = null; DialogResult = DialogResult.OK; Close(); };
        var cancelar = new Button { Text = "Cancelar", DialogResult = DialogResult.Cancel, Location = new Point(372, 176), Width = 72 };
        AcceptButton = salvar;
        CancelButton = cancelar;
        Controls.AddRange(new Control[] { lbl, link, caixa, mostrar, salvar, remover, cancelar });
    }
}

class JanelaAtalho : Form
{
    public Atalho Resultado;
    TextBox caixa = new TextBox();

    public JanelaAtalho(Atalho atual)
    {
        Resultado = new Atalho { Tecla = atual.Tecla, Mods = atual.Mods };
        Text = "PrintTexto - Configurar atalho";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size(380, 150);
        Font = new Font("Segoe UI", 9.5f);
        TopMost = true;
        Icon = AppBandeja.Icone;

        var lbl = new Label
        {
            Text = "Clique na caixa abaixo e pressione a combinação de teclas\n(ex.: Print Screen, Ctrl + Shift + X):",
            Location = new Point(14, 12), AutoSize = true
        };
        caixa.Location = new Point(16, 56);
        caixa.Width = 348;
        caixa.ReadOnly = true;
        caixa.BackColor = Color.White;
        caixa.TextAlign = HorizontalAlignment.Center;
        caixa.Font = new Font("Segoe UI", 12f, FontStyle.Bold);
        caixa.Text = Resultado.ToString();
        caixa.ShortcutsEnabled = false;
        caixa.KeyDown += (s, e) => { e.SuppressKeyPress = true; e.Handled = true; Registrar(e.KeyCode, e.Modifiers); };
        caixa.KeyUp += (s, e) => { if (e.KeyCode == Keys.PrintScreen) Registrar(e.KeyCode, e.Modifiers); };

        var ok = new Button { Text = "Salvar", DialogResult = DialogResult.OK, Location = new Point(196, 106), Width = 80 };
        var cancelar = new Button { Text = "Cancelar", DialogResult = DialogResult.Cancel, Location = new Point(284, 106), Width = 80 };
        CancelButton = cancelar;
        Controls.AddRange(new Control[] { lbl, caixa, ok, cancelar });
    }

    protected override bool ProcessDialogKey(Keys keyData)
    {
        // deixa Tab/Enter/Esc chegarem na caixa enquanto ela tem o foco
        if (caixa.Focused) return false;
        return base.ProcessDialogKey(keyData);
    }

    void Registrar(Keys tecla, Keys mods)
    {
        if (tecla == Keys.ControlKey || tecla == Keys.ShiftKey || tecla == Keys.Menu ||
            tecla == Keys.LWin || tecla == Keys.RWin) return;
        Resultado.Tecla = tecla;
        Resultado.Mods = mods;
        caixa.Text = Resultado.ToString();
    }
}

// ---------------------------------------------------------------- Selecao na tela
class JanelaSelecao : Form
{
    readonly Bitmap print, escuro;
    Point? inicio;
    Rectangle sel = Rectangle.Empty;
    public Rectangle Selecao { get { return sel; } }
    readonly Pen caneta = new Pen(Color.DeepSkyBlue, 2);

    readonly Font fonte = new Font("Segoe UI", 9f, FontStyle.Bold);
    readonly SolidBrush fundoEtiqueta = new SolidBrush(Color.FromArgb(200, 20, 20, 20));

    public JanelaSelecao(Bitmap original, Rectangle tela)
    {
        // Formato PArgb e o mais rapido para o GDI+ desenhar
        print = new Bitmap(original.Width, original.Height, PixelFormat.Format32bppPArgb);
        escuro = new Bitmap(original.Width, original.Height, PixelFormat.Format32bppPArgb);
        using (var g = Graphics.FromImage(print)) g.DrawImageUnscaled(original, 0, 0);
        using (var g = Graphics.FromImage(escuro))
        using (var b = new SolidBrush(Color.FromArgb(110, 0, 0, 0)))
        {
            g.DrawImageUnscaled(original, 0, 0);
            g.FillRectangle(b, 0, 0, escuro.Width, escuro.Height);
        }

        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        Bounds = tela;
        TopMost = true;
        ShowInTaskbar = false;
        Cursor = Cursors.Cross;
        KeyPreview = true;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint |
                 ControlStyles.OptimizedDoubleBuffer | ControlStyles.Opaque, true);
    }

    // Area que precisa ser redesenhada: selecao + borda + etiqueta de tamanho
    Rectangle AreaSuja(Rectangle r)
    {
        if (r.Width == 0 && r.Height == 0) return Rectangle.Empty;
        var a = r; a.Inflate(4, 4);
        return Rectangle.Union(a, Etiqueta(r));
    }

    Rectangle Etiqueta(Rectangle r)
    {
        int y = r.Top - 24 >= 0 ? r.Top - 24 : r.Bottom + 4;
        return new Rectangle(r.Left, y, 110, 22);
    }

    protected override void OnPaintBackground(PaintEventArgs e) { }

    protected override void OnShown(EventArgs e) { base.OnShown(e); Activate(); }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.KeyCode == Keys.Escape) { DialogResult = DialogResult.Cancel; Close(); }
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        if (e.Button == MouseButtons.Right) { DialogResult = DialogResult.Cancel; Close(); return; }
        inicio = e.Location;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (inicio == null) return;
        var a = inicio.Value;
        var nova = new Rectangle(Math.Min(a.X, e.X), Math.Min(a.Y, e.Y), Math.Abs(e.X - a.X), Math.Abs(e.Y - a.Y));
        if (nova == sel) return;
        var suja = Rectangle.Union(AreaSuja(sel), AreaSuja(nova));
        sel = nova;
        Invalidate(suja);
        Update(); // desenha ja, sem esperar a fila de mensagens
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        if (inicio == null) return;
        inicio = null;
        DialogResult = (sel.Width > 3 && sel.Height > 3) ? DialogResult.OK : DialogResult.Cancel;
        Close();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        var clip = e.ClipRectangle;
        g.CompositingMode = CompositingMode.SourceCopy;
        g.InterpolationMode = InterpolationMode.NearestNeighbor;
        g.DrawImage(escuro, clip, clip, GraphicsUnit.Pixel);

        if (sel.Width > 0 && sel.Height > 0)
        {
            var dentro = Rectangle.Intersect(sel, clip);
            if (!dentro.IsEmpty) g.DrawImage(print, dentro, dentro, GraphicsUnit.Pixel);
            g.CompositingMode = CompositingMode.SourceOver;
            g.DrawRectangle(caneta, sel);

            var et = Etiqueta(sel);
            g.FillRectangle(fundoEtiqueta, et);
            TextRenderer.DrawText(g, sel.Width + " x " + sel.Height, fonte, et, Color.White,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            print.Dispose(); escuro.Dispose(); caneta.Dispose();
            fonte.Dispose(); fundoEtiqueta.Dispose();
        }
        base.Dispose(disposing);
    }
}

// ---------------------------------------------------------------- Bandeja + atalho global
class AppBandeja : ApplicationContext
{
    [DllImport("user32.dll")] static extern bool RegisterHotKey(IntPtr hWnd, int id, uint mods, uint vk);
    [DllImport("user32.dll")] static extern bool UnregisterHotKey(IntPtr hWnd, int id);
    const int ID = 1;
    const uint MOD_ALT = 1, MOD_CONTROL = 2, MOD_SHIFT = 4, MOD_NOREPEAT = 0x4000;
    const string CHAVE_RUN = @"Software\Microsoft\Windows\CurrentVersion\Run";

    public static Icon Icone = CarregarIcone();

    static Icon CarregarIcone()
    {
        using (var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("PrintTexto.ico"))
            return s != null ? new Icon(s, SystemInformation.SmallIconSize) : SystemIcons.Application;
    }

    readonly NotifyIcon bandeja = new NotifyIcon();
    readonly JanelaMensagens janela;
    readonly ToolStripMenuItem itemCapturar, itemIniciar;
    Atalho atalho;
    bool ocupado;
    bool atualizando;
    readonly System.Windows.Forms.Timer timerAtualizacao = new System.Windows.Forms.Timer();

    public AppBandeja(string versaoAnterior = null)
    {
        janela = new JanelaMensagens(Capturar);
        atalho = Atalho.Carregar();
        Atualizador.Limpar();

        var menu = new ContextMenuStrip();
        itemCapturar = new ToolStripMenuItem("Copiar texto da tela", null, (s, e) => CapturarComAtraso());
        itemCapturar.Font = new Font(itemCapturar.Font, FontStyle.Bold);
        itemIniciar = new ToolStripMenuItem("Iniciar com o Windows", null, (s, e) => AlternarIniciar());
        menu.Items.Add(itemCapturar);
        menu.Items.Add(new ToolStripMenuItem("Configurar atalho...", null, (s, e) => Configurar()));
        var itemQuebras = new ToolStripMenuItem("Manter quebras de linha", null,
            (s, e) => Opcoes.ManterQuebras = !Opcoes.ManterQuebras);
        menu.Items.Add(new ToolStripMenuItem("Configurar Claude (leitura precisa)...", null, (s, e) =>
        {
            using (var f = new JanelaChave())
                if (f.ShowDialog() == DialogResult.OK)
                    Avisar("PrintTexto", ClaudeOcr.TemChave
                        ? "Claude ativado: a leitura será feita pela IA."
                        : "Chave removida: usando o OCR do Windows.", ToolTipIcon.Info);
        }));
        menu.Items.Add(itemQuebras);
        menu.Items.Add(itemIniciar);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(new ToolStripMenuItem("Verificar atualizações", null, (s, e) => VerificarAtualizacao(true)));
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(new ToolStripMenuItem("Sair", null, (s, e) => Sair()));
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(new ToolStripMenuItem("Versão " + Atualizador.VersaoTexto(Atualizador.Atual)) { Enabled = false });
        menu.Items.Add(new ToolStripMenuItem("Made by Andrey") { Enabled = false });
        menu.Opening += (s, e) =>
        {
            itemIniciar.Checked = IniciaComWindows();
            itemQuebras.Checked = Opcoes.ManterQuebras;
        };

        bandeja.Icon = Icone;
        bandeja.ContextMenuStrip = menu;
        bandeja.Visible = true;
        bandeja.MouseClick += (s, e) => { if (e.Button == MouseButtons.Left) CapturarComAtraso(); };

        if (!AtivarAtalho())
        {
            Avisar("Atalho indisponível",
                "O atalho " + atalho + " já está em uso por outro programa. Clique com o botão direito no ícone > Configurar atalho.",
                ToolTipIcon.Warning);
        }
        else if (versaoAnterior != null)
        {
            Avisar("PrintTexto atualizado", "Versão " + versaoAnterior + " → " + Atualizador.VersaoTexto(Atualizador.Atual) +
                ". Continue usando " + atalho + ".", ToolTipIcon.Info);
        }
        else
        {
            Avisar("PrintTexto está ativo", "Pressione " + atalho + " para copiar texto da tela.", ToolTipIcon.Info);
        }

        // procura atualizacao 1 minuto depois de abrir e depois a cada 6 horas
        timerAtualizacao.Interval = 60 * 1000;
        timerAtualizacao.Tick += (s, e) => { timerAtualizacao.Interval = 6 * 60 * 60 * 1000; VerificarAtualizacao(false); };
        timerAtualizacao.Start();
    }

    async void VerificarAtualizacao(bool manual)
    {
        if (atualizando) return;
        if (!Atualizador.Configurado) { if (manual) Avisar("PrintTexto", "Atualização automática não configurada.", ToolTipIcon.Info); return; }
        atualizando = true;
        try
        {
            string erro = null;
            var r = await Atualizador.Verificar(m => erro = m);
            if (r == Atualizador.Resultado.Atualizou)
            {
                Sair();   // a versao nova ja foi aberta e assume daqui
                return;
            }
            if (manual)
            {
                if (r == Atualizador.Resultado.SemNovidade)
                    Avisar("PrintTexto", "Você já tem a versão mais recente (" + Atualizador.VersaoTexto(Atualizador.Atual) + ").", ToolTipIcon.Info);
                else
                    Avisar("Não foi possível verificar", erro ?? "Erro desconhecido.", ToolTipIcon.Warning);
            }
        }
        finally { atualizando = false; }
    }

    bool AtivarAtalho()
    {
        UnregisterHotKey(janela.Handle, ID);
        uint m = MOD_NOREPEAT;
        if ((atalho.Mods & Keys.Control) != 0) m |= MOD_CONTROL;
        if ((atalho.Mods & Keys.Shift) != 0) m |= MOD_SHIFT;
        if ((atalho.Mods & Keys.Alt) != 0) m |= MOD_ALT;
        bool ok = RegisterHotKey(janela.Handle, ID, m, (uint)atalho.Tecla);
        bandeja.Text = ok ? "PrintTexto (" + atalho + ")" : "PrintTexto (atalho indisponível)";
        itemCapturar.ShortcutKeyDisplayString = ok ? atalho.ToString() : "";
        return ok;
    }

    void Configurar()
    {
        using (var f = new JanelaAtalho(atalho))
        {
            if (f.ShowDialog() != DialogResult.OK) return;
            var anterior = atalho;
            atalho = f.Resultado;
            if (AtivarAtalho())
            {
                atalho.Salvar();
                Avisar("Atalho salvo", "Agora use " + atalho + " para copiar texto da tela.", ToolTipIcon.Info);
            }
            else
            {
                MessageBox.Show("O atalho " + atalho + " já está em uso por outro programa (ou pelo Windows).\nEscolha outra combinação.",
                    "PrintTexto", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                atalho = anterior;
                AtivarAtalho();
            }
        }
    }

    void CapturarComAtraso()
    {
        // espera o menu da bandeja sumir antes do print
        var t = new System.Windows.Forms.Timer { Interval = 200 };
        t.Tick += (s, e) => { t.Stop(); t.Dispose(); Capturar(); };
        t.Start();
    }

    async void Capturar()
    {
        if (ocupado) return;
        ocupado = true;
        try
        {
            Rectangle tela = SystemInformation.VirtualScreen;
            Rectangle sel;
            Bitmap recorte;
            using (var print = new Bitmap(tela.Width, tela.Height, PixelFormat.Format32bppArgb))
            {
                using (var g = Graphics.FromImage(print))
                    g.CopyFromScreen(tela.Left, tela.Top, 0, 0, print.Size);

                using (var f = new JanelaSelecao(print, tela))
                {
                    if (f.ShowDialog() != DialogResult.OK) return;
                    sel = f.Selecao;
                }
                recorte = print.Clone(sel, print.PixelFormat);
            }

            string texto = null, aviso = null;
            using (recorte)
            {
                if (ClaudeOcr.TemChave)
                {
                    bandeja.Text = "PrintTexto - lendo com o Claude...";
                    try { texto = await ClaudeOcr.Ler(recorte, Opcoes.ManterQuebras); }
                    catch (Exception ex) { aviso = ex.Message + " Usado o OCR do Windows."; }
                    finally { bandeja.Text = "PrintTexto (" + atalho + ")"; }
                }
                if (texto == null) texto = await Ocr.Ler(recorte, Opcoes.ManterQuebras);
            }

            if (string.IsNullOrWhiteSpace(texto))
            {
                Avisar("PrintTexto", aviso ?? "Nenhum texto encontrado na área selecionada.", ToolTipIcon.Warning);
            }
            else
            {
                Clipboard.SetText(texto);
                string previa = texto.Length > 150 ? texto.Substring(0, 150) + "..." : texto;
                if (aviso != null) Avisar("Copiado com o OCR do Windows", aviso, ToolTipIcon.Warning);
                else Avisar("Texto copiado! (CTRL+V)", previa, ToolTipIcon.Info);
            }
        }
        catch (Exception ex)
        {
            Avisar("Erro no PrintTexto", ex.Message, ToolTipIcon.Error);
        }
        finally { ocupado = false; }
    }

    void Avisar(string titulo, string texto, ToolTipIcon tipo)
    {
        bandeja.ShowBalloonTip(3000, titulo, texto, tipo);
    }

    static bool IniciaComWindows()
    {
        using (var k = Registry.CurrentUser.OpenSubKey(CHAVE_RUN))
            return k != null && k.GetValue("PrintTexto") != null;
    }

    public static void DefinirIniciar(string exe, bool ligar)
    {
        using (var k = Registry.CurrentUser.CreateSubKey(CHAVE_RUN))
        {
            if (ligar) k.SetValue("PrintTexto", "\"" + exe + "\"");
            else k.DeleteValue("PrintTexto", false);
        }
    }

    void AlternarIniciar()
    {
        DefinirIniciar(Application.ExecutablePath, !IniciaComWindows());
        itemIniciar.Checked = IniciaComWindows();
    }

    void Sair()
    {
        timerAtualizacao.Stop();
        UnregisterHotKey(janela.Handle, ID);
        bandeja.Visible = false;
        bandeja.Dispose();
        janela.DestroyHandle();
        ExitThread();
    }
}

// Janela invisivel que recebe a mensagem do atalho global
class JanelaMensagens : NativeWindow
{
    readonly Action aoAtalho;
    public JanelaMensagens(Action aoAtalho)
    {
        this.aoAtalho = aoAtalho;
        CreateHandle(new CreateParams());
    }
    protected override void WndProc(ref Message m)
    {
        if (m.Msg == 0x0312) aoAtalho(); // WM_HOTKEY
        base.WndProc(ref m);
    }
}
