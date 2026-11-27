// Ocr.cs - leitura de texto com o OCR do Windows, "tunado" para documentos em portugues:
//  1) prepara a imagem (tons de cinza, contraste, fundo escuro invertido, margem branca)
//  2) le em varias escalas e escolhe a leitura com menos palavras erradas
//  3) reordena as palavras pela posicao na tela (linhas na ordem certa)
//  4) regras para nº, m², numeros (S->5, O->0...) e espacos antes de pontuacao
//  5) corrige palavras com o corretor ortografico pt-BR do Windows, aceitando so trocas
//     tipicas de OCR (acentos, ç, rn->m, l->i ...), sem mexer em nomes proprios
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Windows.Foundation;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using Windows.Storage.Streams;

class Palavra
{
    public string Texto;
    public double X, Y, W, H;
    public double Cy { get { return Y + H / 2; } }
}

class Linha
{
    public List<Palavra> Palavras = new List<Palavra>();
    public double Topo = double.MaxValue, Base = double.MinValue;
    public string Texto { get { return string.Join(" ", Palavras.Select(p => p.Texto)); } }
    public string Final;   // texto da linha depois das regras
    public double Nota;
}

static class Ocr
{
    static readonly double[] Escalas = { 1.5, 2, 2.5, 3, 4 };
    static readonly System.Globalization.CultureInfo PtBr = new System.Globalization.CultureInfo("pt-BR");

    // Para testes: guarda a nota de cada escala
    public static string Diagnostico = "";
    public static string TestarRegras(string t) { var o = Ortografia.Criar(); return Corrigir(Regras(t), o); }

    public static async Task<string> Ler(Bitmap origem, bool manterQuebras)
    {
        OcrEngine engine = null;
        try { engine = OcrEngine.TryCreateFromLanguage(new Windows.Globalization.Language("pt-BR")); } catch { }
        if (engine == null) engine = OcrEngine.TryCreateFromUserProfileLanguages();
        if (engine == null) throw new Exception("Nenhum idioma de OCR instalado no Windows.");

        Ortografia corretor = null;
        bool criouCorretor = false;
        var leituras = new List<List<Linha>>();
        var diag = new StringBuilder();

        using (var preparada = Preparar(origem))
        {
            int max = (int)OcrEngine.MaxImageDimension;
            var escalas = Escalas.Where(s => preparada.Width * s <= max && preparada.Height * s <= max &&
                                             (double)preparada.Width * s * preparada.Height * s <= 40e6).ToList();
            if (escalas.Count == 0)
                escalas.Add(Math.Min(1.0, Math.Min((double)max / preparada.Width, (double)max / preparada.Height)));

            foreach (var s in escalas)
            {
                var palavras = await Reconhecer(engine, preparada, s);
                if (!criouCorretor) { corretor = Ortografia.Criar(); criouCorretor = true; }

                var linhas = Agrupar(palavras);
                foreach (var l in linhas) { l.Final = Regras(l.Texto); l.Nota = Nota(l.Final, corretor); }
                leituras.Add(linhas);
                diag.AppendFormat("escala {0}: nota {1:0.0}\r\n", s, linhas.Sum(l => l.Nota));
            }
        }
        Diagnostico = diag.ToString();

        // Usa a escala com melhor nota como base e, linha por linha, troca pela melhor leitura entre as escalas
        var base_ = leituras.OrderByDescending(ls => ls.Sum(l => l.Nota)).First();
        var finais = new List<Linha>();
        foreach (var r in base_)
        {
            double h = Math.Max(1, r.Base - r.Topo);
            // a mesma linha lida em cada escala
            var cand = new List<Linha>();
            foreach (var ls in leituras)
            {
                Linha achou = null;
                foreach (var o in ls)
                    if (Math.Abs(o.Topo - r.Topo) < 0.5 * h && Math.Abs(o.Base - r.Base) < 0.5 * h &&
                        (achou == null || Math.Abs(o.Topo - r.Topo) < Math.Abs(achou.Topo - r.Topo)))
                        achou = o;
                if (achou != null) cand.Add(achou);
            }
            // consenso: a leitura mais parecida com as demais (erros aleatorios de uma escala perdem),
            // com a nota (ortografia, lixo) como desempate
            Linha melhor = r;
            double melhorPontos = double.MaxValue;
            foreach (var c in cand)
            {
                double dist = cand.Where(o => o != c).Sum(o => (double)Distancia(c.Final, o.Final));
                if (cand.Count > 1) dist /= cand.Count - 1;
                double pontos = dist - 1.5 * c.Nota;
                if (pontos < melhorPontos) { melhorPontos = pontos; melhor = c; }
            }
            finais.Add(new Linha { Topo = r.Topo, Base = r.Base, Final = melhor.Final, Nota = melhor.Nota });
        }
        // linhas que a escala base perdeu por completo, mas outra escala leu
        foreach (var ls in leituras)
        {
            if (ls == base_) continue;
            foreach (var o in ls)
            {
                bool existe = finais.Any(f => Math.Min(f.Base, o.Base) - Math.Max(f.Topo, o.Topo) > 0.3 * Math.Min(f.Base - f.Topo, o.Base - o.Topo));
                if (!existe && o.Nota > 0 && !string.IsNullOrWhiteSpace(o.Final)) finais.Add(new Linha { Topo = o.Topo, Base = o.Base, Final = o.Final, Nota = o.Nota });
            }
        }
        finais.Sort((a, b) => a.Topo.CompareTo(b.Topo));

        string texto = Regras(Montar(finais, manterQuebras));
        if (string.IsNullOrWhiteSpace(texto)) return "";
        string corrigido = Corrigir(texto, corretor);
        Diagnostico += "ANTES: " + texto + "\r\nDEPOIS: " + corrigido + "\r\n";
        return corrigido;
    }

    // ------------------------------------------------------------ imagem
    static Bitmap Preparar(Bitmap src)
    {
        int w = src.Width, h = src.Height;
        var lum = new byte[w * h];
        using (var c = new Bitmap(w, h, PixelFormat.Format32bppArgb))
        {
            using (var g = Graphics.FromImage(c)) g.DrawImage(src, 0, 0, w, h);
            var bd = c.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            var px = new byte[bd.Stride * h];
            Marshal.Copy(bd.Scan0, px, 0, px.Length);
            c.UnlockBits(bd);
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                {
                    int i = y * bd.Stride + x * 4;
                    lum[y * w + x] = (byte)((px[i + 2] * 299 + px[i + 1] * 587 + px[i] * 114) / 1000);
                }
        }

        // fundo escuro (modo escuro, tela preta)? inverte para texto escuro em fundo claro
        long somaBorda = 0; int nBorda = 0;
        for (int x = 0; x < w; x++) { somaBorda += lum[x] + lum[(h - 1) * w + x]; nBorda += 2; }
        for (int y = 0; y < h; y++) { somaBorda += lum[y * w] + lum[y * w + w - 1]; nBorda += 2; }
        if (somaBorda / (double)nBorda < 110)
            for (int i = 0; i < lum.Length; i++) lum[i] = (byte)(255 - lum[i]);

        // estica o contraste (1% mais escuro -> preto, 1% mais claro -> branco)
        var hist = new int[256];
        foreach (var v in lum) hist[v]++;
        int lo = Percentil(hist, lum.Length, 0.01), hi = Percentil(hist, lum.Length, 0.99);
        if (hi - lo >= 40)
            for (int i = 0; i < lum.Length; i++)
            {
                int v = (lum[i] - lo) * 255 / (hi - lo);
                lum[i] = (byte)(v < 0 ? 0 : (v > 255 ? 255 : v));
            }

        // margem branca: o OCR do Windows perde letras encostadas na borda
        int m = 16;
        int W = w + 2 * m, H = h + 2 * m;
        var saida = new Bitmap(W, H, PixelFormat.Format24bppRgb);
        var bo = saida.LockBits(new Rectangle(0, 0, W, H), ImageLockMode.WriteOnly, PixelFormat.Format24bppRgb);
        var o = new byte[bo.Stride * H];
        for (int i = 0; i < o.Length; i++) o[i] = 255;
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                byte v = lum[y * w + x];
                int i = (y + m) * bo.Stride + (x + m) * 3;
                o[i] = o[i + 1] = o[i + 2] = v;
            }
        Marshal.Copy(o, 0, bo.Scan0, o.Length);
        saida.UnlockBits(bo);
        return saida;
    }

    static int Percentil(int[] hist, int total, double p)
    {
        long alvo = (long)(total * p), acc = 0;
        for (int i = 0; i < 256; i++) { acc += hist[i]; if (acc > alvo) return i; }
        return 255;
    }

    static async Task<List<Palavra>> Reconhecer(OcrEngine engine, Bitmap bmp, double s)
    {
        byte[] dados;
        int W = (int)Math.Round(bmp.Width * s), H = (int)Math.Round(bmp.Height * s);
        using (var grande = new Bitmap(W, H, PixelFormat.Format24bppRgb))
        {
            using (var g = Graphics.FromImage(grande))
            {
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.DrawImage(bmp, 0, 0, W, H);
            }
            using (var ms = new MemoryStream()) { grande.Save(ms, ImageFormat.Bmp); dados = ms.ToArray(); }
        }

        var lista = new List<Palavra>();
        using (var stream = new InMemoryRandomAccessStream())
        {
            var w = new DataWriter(stream);
            w.WriteBytes(dados);
            await Aguardar(w.StoreAsync());
            w.DetachStream();
            stream.Seek(0);
            var decoder = await Aguardar(BitmapDecoder.CreateAsync(stream));
            using (var soft = await Aguardar(decoder.GetSoftwareBitmapAsync()))
            {
                var res = await Aguardar(engine.RecognizeAsync(soft));
                foreach (var l in res.Lines)
                    foreach (var p in l.Words)
                        lista.Add(new Palavra
                        {
                            Texto = p.Text,
                            X = p.BoundingRect.X / s, Y = p.BoundingRect.Y / s,
                            W = p.BoundingRect.Width / s, H = p.BoundingRect.Height / s
                        });
            }
        }
        return lista;
    }

    // ------------------------------------------------------------ montagem do texto
    // Agrupa as palavras em linhas pela posicao vertical e ordena da esquerda para a direita.
    static List<Linha> Agrupar(List<Palavra> palavras)
    {
        var linhas = new List<Linha>();
        foreach (var p in palavras.OrderBy(q => q.Cy))
        {
            Linha alvo = null;
            double melhor = 0;
            foreach (var l in linhas)
            {
                double sobre = Math.Min(l.Base, p.Y + p.H) - Math.Max(l.Topo, p.Y);
                double minH = Math.Min(l.Base - l.Topo, p.H);
                if (minH > 0 && sobre / minH > 0.5 && sobre / minH > melhor) { melhor = sobre / minH; alvo = l; }
            }
            if (alvo == null) { alvo = new Linha(); linhas.Add(alvo); }
            alvo.Palavras.Add(p);
            alvo.Topo = Math.Min(alvo.Topo, p.Y);
            alvo.Base = Math.Max(alvo.Base, p.Y + p.H);
        }
        foreach (var l in linhas) l.Palavras.Sort((a, b) => a.X.CompareTo(b.X));
        linhas.Sort((a, b) => a.Topo.CompareTo(b.Topo));
        return linhas;
    }

    static string Montar(List<Linha> linhas, bool manterQuebras)
    {
        linhas = linhas.Where(l => !string.IsNullOrWhiteSpace(l.Final)).ToList();
        if (linhas.Count == 0) return "";
        if (manterQuebras) return string.Join("\r\n", linhas.Select(l => l.Final));

        // distancia normal entre linhas (mediana); bem maior que isso = novo paragrafo
        var passos = Enumerable.Range(1, Math.Max(0, linhas.Count - 1))
            .Select(i => linhas[i].Topo - linhas[i - 1].Topo).OrderBy(x => x).ToList();
        double passo = passos.Count > 0 ? passos[passos.Count / 2] : 0;

        var sb = new StringBuilder(linhas[0].Final);
        for (int i = 1; i < linhas.Count; i++)
        {
            string t = linhas[i].Final;
            if (linhas[i].Topo - linhas[i - 1].Topo > passo * 1.45) { sb.Append("\r\n").Append(t); continue; }
            int k = sb.Length;
            // palavra hifenizada no fim da linha ("pro-" + "priedade") -> "propriedade"
            if (k >= 2 && sb[k - 1] == '-' && char.IsLetter(sb[k - 2]) && t.Length > 0 && char.IsLower(t[0]))
                sb.Length = k - 1;
            else
                sb.Append(' ');
            sb.Append(t);
        }
        return sb.ToString();
    }

    // ------------------------------------------------------------ regras de texto
    const string Unid = @"(?=\s?(?:metros|metro|m²|m2|m\b|cm|km|ha\b|hectares|%))";

    static string MapaDigitos(string s)
    {
        var sb = new StringBuilder(s);
        for (int i = 0; i < sb.Length; i++)
            switch (sb[i])
            {
                case 'S': sb[i] = '5'; break;
                case 'O': case 'o': sb[i] = '0'; break;
                case 'I': case 'l': sb[i] = '1'; break;
                case 'B': sb[i] = '8'; break;
                case 'Z': sb[i] = '2'; break;
            }
        return sb.ToString();
    }

    static string Regras(string t)
    {
        // palavra quase toda em maiusculas com uma letra minuscula perdida: "MATRíCULA" -> "MATRÍCULA"
        t = Regex.Replace(t, @"\b[A-Za-zÀ-ÿ]{4,}\b", m =>
        {
            int up = m.Value.Count(char.IsUpper);
            return (up >= m.Value.Length - 1 && up < m.Value.Length && char.IsUpper(m.Value[0]) && char.IsUpper(m.Value[m.Value.Length - 1]))
                ? m.Value.ToUpper(PtBr) : m.Value;
        });

        // travessao colado entre letras/numeros e hifen: "BNV—513"
        t = Regex.Replace(t, @"(?<=\w)\s?[—–]\s?(?=\w)", m => m.Value.Trim().Length == m.Value.Length ? "-" : m.Value);
        t = Regex.Replace(t, @"(?<=\w)[—–](?=\w)", "-");

        // espaco antes de pontuacao: "Zading) ," -> "Zading),"  /  "( texto" -> "(texto"
        t = Regex.Replace(t, @"(?<=\S) +([,.;:!?)%])(?=\s|$)", "$1");
        t = Regex.Replace(t, @"\( +", "(");

        // numeros com letras parecidas: "R.3-S.765" -> "R.3-5.765"
        t = Regex.Replace(t, @"(?<![A-Za-zÀ-ÿ])[0-9SOoIlBZ][0-9SOoIlBZ.,\-/]*[0-9SOoIlBZ](?![A-Za-zÀ-ÿ])", m =>
        {
            int dig = m.Value.Count(char.IsDigit);
            int let = m.Value.Count(char.IsLetter);
            return (dig >= 2 && let > 0 && dig >= let * 2) ? MapaDigitos(m.Value) : m.Value;
        });

        // decimais e milhares separados pelo OCR: "385, 40 metros" -> "385,40 metros" / "1. 234" -> "1.234"
        t = Regex.Replace(t, @"(\d), ?([0-9SOoIlBZ]{2})" + Unid, m => m.Groups[1].Value + "," + MapaDigitos(m.Groups[2].Value));
        t = Regex.Replace(t, @"\b([Il1])\. ?(\d{3})\b", "1.$2");
        t = Regex.Replace(t, @"(\d)\. (\d{3})\b", "$1.$2");

        // "Ficha OI", "Livro O2", "Lote l5" -> numeros
        t = Regex.Replace(t, @"\b(Ficha|FICHA|Folha|FOLHA|fls?\.?|Fls?\.?|Livro|LIVRO|Lote|LOTE|Quadra|QUADRA)\s([OoIl0-9]{1,5})\b",
            m => m.Groups[1].Value + " " + MapaDigitos(m.Groups[2].Value));

        // nº: "no 12.345", "ne 15", "n? 123" -> "nº 12.345" (nao mexe em "no 3º andar")
        t = Regex.Replace(t, @"\b([Nn])[oO°0e?9qQ]\.?\s?(\d[\d.,/\-]*)(?![\dºª°oa])", "$1º $2");
        // "lote na 07", "MATRICULA NA 10.797" (nº de maquina de escrever, com o sublinhado)
        t = Regex.Replace(t, @"\b(lote|LOTE|Lote|MATRICULA|MATRÍCULA|Matricula|Matrícula|Lei|LEI|sob o|CPF|CPF sob|Área|área|ÁREA|Quadra|quadra) ([Nn])[aA] (\d)", "$1 $2º $3");
        t = Regex.Replace(t, @"\b([Nn])[aA] (0\d)\b", "$1º $2");   // "na 03" nunca e' preposicao antes de numero com zero
        t = Regex.Replace(t, @"\b([Nn])\s?[°º]\s?(\d)", "$1º $2");
        t = Regex.Replace(t, @"\b([Nn]º \d) (\d)\b(?![.,]\d)", "$1$2");   // "nº 1 5" -> "nº 15"

        // "rn2" e' o OCR lendo "m2" errado. Nao troca m2 por m²: muitas matriculas escrevem "m2" mesmo.
        t = Regex.Replace(t, @"(\d\s?)rn([23])(?![.,]?\d)(?=\W|$)", "$1m$2");

        // aspas curvas -> retas
        t = t.Replace('“', '"').Replace('”', '"').Replace('″', '"').Replace('‘', '\'').Replace('’', '\'').Replace('′', '\'');

        // coordenadas e azimutes: o OCR le o simbolo de grau como "0", "o" ou "º"
        //   "-4902626,713'"  -> "-49°26'26,713""     "-26047'33,866""  -> "-26°47'33,866""
        //   "142023'"        -> "142°23'"
        t = Regex.Replace(t, @"(?<![\d.,])(-?\d{1,3})\s?[0°ºo]\s?([0-5]\d)\s?['`]?\s?([0-5]\d[,.]\d{1,4})\s?(?:""|''|')", "$1°$2'$3\"");
        t = Regex.Replace(t, @"(?<![\d.,])(\d{1,3})\s?[0°ºo]\s?([0-5]\d)\s?['`](?![\d])", "$1°$2'");

        // lixo solto entre palavras
        t = Regex.Replace(t, @" [•·¤] ", " ");

        // datas: "06 de marco de 1996" -> "06 de março de 1996"
        t = Regex.Replace(t, @"\b(de )marco( de \d{4})", "$1março$2");

        // codigos com letras no lugar de numeros: "SC-IIO" -> "SC-110", "R. OI" -> "R. 01"
        t = Regex.Replace(t, @"\b([A-Z]{2,4}-)([0-9IlOoSB]{2,4})\b", m =>
            m.Groups[2].Value.Any(char.IsDigit) || m.Groups[2].Value.All(c => "IlO".IndexOf(c) >= 0)
                ? m.Groups[1].Value + MapaDigitos(m.Groups[2].Value) : m.Value);
        t = Regex.Replace(t, @"\b(R\.|Av\.|AV\.|R-|Av-)\s?([0-9IlOo]{1,3})(?=[\s,.\-])", m =>
            m.Groups[1].Value + (m.Value.Contains(" ") ? " " : "") + MapaDigitos(m.Groups[2].Value));

        // terminacoes que em documentos levam acento e o dicionario aceita sem: "proprietario", "cartorio"
        t = Regex.Replace(t, @"\b([A-Za-zÀ-ÿ]{3,}[bcdfgjlmnpqrstvxz])(ari|ori)(os?)\b", m =>
        {
            string raiz = m.Groups[1].Value, suf = m.Groups[2].Value, fim = m.Groups[3].Value;
            bool caixaAlta = raiz.All(c => !char.IsLower(c));
            string v = suf == "ari" ? "ári" : "óri";
            if (raiz.Any(c => "áéíóúâêôãõÁÉÍÓÚÂÊÔÃÕ".IndexOf(c) >= 0)) return m.Value; // ja tem acento
            return raiz + v + fim;
        });

        // palavras validas em portugues, mas que em documentos sao erro de leitura
        t = Regex.Replace(t, @"\b(?:corn|coro|corri)\b", "com");
        t = Regex.Replace(t, @"\bcor\.(?= [a-zà-ú])", "com");
        t = Regex.Replace(t, @"\btua\b", "rua");
        t = Regex.Replace(t, @"\b(deste|daí|dali|que) seque\b", "$1 segue");
        // travessao entre espacos: em matriculas e' o hifen comum ("2-1925 - 27.08.86")
        t = Regex.Replace(t, @" [—–] ", " - ");
        return t;
    }

    // ------------------------------------------------------------ nota de qualidade
    static double Nota(string t, Ortografia corretor)
    {
        var palavras = Regex.Matches(t, @"[A-Za-zÀ-ÿ]{2,}").Cast<Match>().Select(m => m.Value).ToList();
        double nota = palavras.Count;
        // numeros bem formados tambem contam (linhas so com numeros, ex.: inscricao imobiliaria)
        nota += Regex.Matches(t, @"(?<![\w])\d[\d.,/\-]*\d(?![A-Za-zÀ-ÿ])").Count;
        // palavras com mistura estranha de maiusculas ("lvLôTPdCTJLA") costumam ser lixo
        nota -= 2 * palavras.Count(p => Regex.IsMatch(p, @"[a-zà-ÿ][A-ZÀ-Ý]"));
        // numeros com letras no meio ("123.4%.789-cn", "02m3.0456m1") e simbolos estranhos
        nota -= 2 * Regex.Matches(t, @"\d[A-Za-zÀ-ÿ%?]+[.,\-]?\d|\d[.,\-][a-zà-ÿ]{1,2}\b|[a-zà-ÿ]\.[a-zà-ÿ]{2,}|\d[A-Z]{1,3}\b|\d{3} \d{3}[.,]").Count;
        nota -= 2 * t.Count(c => "ÜÖÄËÏüöäëï¢©®¥£€§¶|\\~^¬¤".IndexOf(c) >= 0);
        if (corretor != null)
            nota -= 3 * corretor.Verificar(t).Count(e => e.Tam >= 2);
        return nota;
    }

    // ------------------------------------------------------------ correcao ortografica
    static string Corrigir(string t, Ortografia corretor)
    {
        if (corretor == null) return t;
        var sb = new StringBuilder(t);

        foreach (var e in corretor.Verificar(t).OrderByDescending(x => x.Inicio))
        {
            if (e.Inicio + e.Tam > t.Length) continue;
            string palavra = t.Substring(e.Inicio, e.Tam);
            if (palavra.Length < 3 || palavra.Any(char.IsDigit) || !palavra.All(c => char.IsLetter(c) || c == '-')) continue;

            bool maiuscula = char.IsUpper(palavra[0]);
            bool tudoMaiusculo = palavra.Count(char.IsUpper) >= palavra.Count(char.IsLetter) - 1 && palavra.Length >= 3;
            bool inicioFrase = InicioDeFrase(t, e.Inicio);
            string busca = tudoMaiusculo ? palavra.ToLower(PtBr) : palavra;

            // CAIXA ALTA sem acento e' comum em matriculas antigas (MATRICULA, IMOVEL): nao mexe
            if (tudoMaiusculo) continue;
            double limite;
            if (!maiuscula || inicioFrase) limite = Math.Max(1.0, Math.Min(1.5, 0.2 * palavra.Length));
            else limite = 0.6;                                     // nomes proprios: so acentos/letras parecidas

            var candidatos = new List<string>();
            if (e.Acao == 2 && !string.IsNullOrEmpty(e.Troca)) candidatos.Add(e.Troca);
            candidatos.AddRange(corretor.Sugerir(busca));

            string escolhido = null;
            double melhor = double.MaxValue;
            foreach (var c in candidatos.Distinct())
            {
                if (c.Contains(' ')) continue;
                string a = busca.ToLower(PtBr), b = c.ToLower(PtBr);
                if (a == b) continue;
                if (a.StartsWith(b) || b.StartsWith(a)) continue; // nao troca singular/plural, masculino/feminino
                double custo = Custo(a, b);
                if (custo < melhor) { melhor = custo; escolhido = c; }
            }
            if (escolhido == null || melhor > limite) continue;

            if (tudoMaiusculo) escolhido = escolhido.ToUpper(PtBr);
            else if (maiuscula) escolhido = char.ToUpper(escolhido[0], PtBr) + escolhido.Substring(1);
            sb.Remove(e.Inicio, e.Tam).Insert(e.Inicio, escolhido);
        }
        return sb.ToString();
    }

    static int Distancia(string a, string b)
    {
        a = a ?? ""; b = b ?? "";
        var prev = new int[b.Length + 1]; var cur = new int[b.Length + 1];
        for (int j = 0; j <= b.Length; j++) prev[j] = j;
        for (int i = 1; i <= a.Length; i++)
        {
            cur[0] = i;
            for (int j = 1; j <= b.Length; j++)
                cur[j] = Math.Min(Math.Min(prev[j] + 1, cur[j - 1] + 1), prev[j - 1] + (a[i - 1] == b[j - 1] ? 0 : 1));
            var t = prev; prev = cur; cur = t;
        }
        return prev[b.Length];
    }

    static bool InicioDeFrase(string t, int i)
    {
        for (int k = i - 1; k >= 0; k--)
        {
            char c = t[k];
            if (c == ' ') continue;
            return c == '.' || c == ':' || c == '\n' || c == '\r' || c == '!' || c == '?';
        }
        return true;
    }

    static char Base(char c)
    {
        string d = c.ToString().Normalize(NormalizationForm.FormD);
        foreach (char x in d)
            if (System.Globalization.CharUnicodeInfo.GetUnicodeCategory(x) != System.Globalization.UnicodeCategory.NonSpacingMark)
                return x;
        return c;
    }

    static readonly HashSet<string> Parecidas = new HashSet<string>(new[] {
        "li","l1","i1","lt","ft","ec","eo","ao","co","nu","hb","rl","gq","vy","ij","rt","bh","ce","oa"
    }.SelectMany(p => new[] { p, new string(new[] { p[1], p[0] }) }));

    static readonly Dictionary<string, char> DoisPorUm = new Dictionary<string, char> {
        { "rn", 'm' }, { "in", 'm' }, { "ni", 'm' }, { "cl", 'd' }, { "li", 'h' }, { "ii", 'u' },
        { "ri", 'n' }, { "vv", 'w' }, { "lc", 'k' }, { "iu", 'm' }, { "nn", 'm' }
    };

    static double CustoTroca(char x, char y)
    {
        if (x == y) return 0;
        if (Base(x) == Base(y)) return 0.3;                // acento ou cedilha
        if (Parecidas.Contains("" + x + y)) return 0.6;    // letras parecidas
        return 1;
    }

    static double CustoInsercao(char c) { return Base(c) != c ? 0.7 : 1; } // letra acentuada/ç que o OCR perdeu

    // Distancia de edicao com pesos para erros tipicos de OCR
    static double Custo(string a, string b)
    {
        int n = a.Length, m = b.Length;
        var d = new double[n + 1, m + 1];
        for (int i = 1; i <= n; i++) d[i, 0] = i;
        for (int j = 1; j <= m; j++) d[0, j] = d[0, j - 1] + CustoInsercao(b[j - 1]);
        for (int i = 1; i <= n; i++)
            for (int j = 1; j <= m; j++)
            {
                double v = Math.Min(d[i - 1, j - 1] + CustoTroca(a[i - 1], b[j - 1]),
                           Math.Min(d[i - 1, j] + 1, d[i, j - 1] + CustoInsercao(b[j - 1])));
                char u;
                if (i >= 2 && DoisPorUm.TryGetValue(a.Substring(i - 2, 2), out u) && u == b[j - 1])
                    v = Math.Min(v, d[i - 2, j - 1] + 0.5);
                if (j >= 2 && DoisPorUm.TryGetValue(b.Substring(j - 2, 2), out u) && u == a[i - 1])
                    v = Math.Min(v, d[i - 1, j - 2] + 0.5);
                d[i, j] = v;
            }
        return d[n, m];
    }

    // Converte uma operacao assincrona do WinRT em Task (sem depender do SDK do Windows)
    static Task<T> Aguardar<T>(IAsyncOperation<T> op)
    {
        var tcs = new TaskCompletionSource<T>();
        op.Completed = (o, status) =>
        {
            if (status == AsyncStatus.Completed) tcs.TrySetResult(o.GetResults());
            else if (status == AsyncStatus.Error) tcs.TrySetException(o.ErrorCode);
            else tcs.TrySetCanceled();
        };
        return tcs.Task;
    }
}

// ---------------------------------------------------------------- corretor ortografico do Windows (pt-BR)
class ErroOrtografia { public int Inicio, Tam, Acao; public string Troca; }

class Ortografia
{
    ISpellChecker sc;

    public static Ortografia Criar()
    {
        try
        {
            var f = (ISpellCheckerFactory)new SpellCheckerFactoryClass();
            if (!f.IsSupported("pt-BR")) return null;
            return new Ortografia { sc = f.CreateSpellChecker("pt-BR") };
        }
        catch { return null; }
    }

    public List<ErroOrtografia> Verificar(string texto)
    {
        var lista = new List<ErroOrtografia>();
        if (string.IsNullOrEmpty(texto)) return lista;
        var en = sc.Check(texto);
        ISpellingError e;
        while (en.Next(out e) == 0 && e != null)
        {
            lista.Add(new ErroOrtografia
            {
                Inicio = (int)e.StartIndex(), Tam = (int)e.Length(),
                Acao = e.CorrectiveAction(), Troca = e.Replacement()
            });
            Marshal.ReleaseComObject(e);
        }
        Marshal.ReleaseComObject(en);
        return lista;
    }

    public List<string> Sugerir(string palavra)
    {
        var lista = new List<string>();
        var en = sc.Suggest(palavra);
        var buf = new string[1];
        while (lista.Count < 10 && en.Next(1, buf, IntPtr.Zero) == 0) lista.Add(buf[0]);
        Marshal.ReleaseComObject(en);
        return lista;
    }
}

[ComImport, Guid("7AB36653-1796-484B-BDFA-E74F1DB7C1DC")]
class SpellCheckerFactoryClass { }

[ComImport, Guid("8E018A9D-2415-4677-BF08-794EA61F94BB"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface ISpellCheckerFactory
{
    System.Runtime.InteropServices.ComTypes.IEnumString SupportedLanguages();
    [return: MarshalAs(UnmanagedType.Bool)] bool IsSupported([MarshalAs(UnmanagedType.LPWStr)] string languageTag);
    ISpellChecker CreateSpellChecker([MarshalAs(UnmanagedType.LPWStr)] string languageTag);
}

[ComImport, Guid("B6FD0B71-E2BC-4653-8D05-F197E412770B"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface ISpellChecker
{
    [return: MarshalAs(UnmanagedType.LPWStr)] string LanguageTag();
    IEnumSpellingError Check([MarshalAs(UnmanagedType.LPWStr)] string text);
    System.Runtime.InteropServices.ComTypes.IEnumString Suggest([MarshalAs(UnmanagedType.LPWStr)] string word);
}

[ComImport, Guid("803E3BD4-2828-4410-8290-418D1D73C762"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IEnumSpellingError
{
    [PreserveSig] int Next(out ISpellingError value);
}

[ComImport, Guid("B7C82D61-FBE8-4B47-9B27-6C0D2E0DE0A3"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface ISpellingError
{
    uint StartIndex();
    uint Length();
    int CorrectiveAction();
    [return: MarshalAs(UnmanagedType.LPWStr)] string Replacement();
}
