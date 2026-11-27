# PrintTexto

Seleciona uma área da tela (**Ctrl + Print Screen**), lê o texto com o OCR do Windows
(ajustado para matrículas de imóveis) e copia para o **CTRL+V**.

## Instalar

Baixe o `PrintTexto.exe` do [último Release](https://github.com/AndreyFelippi/PrintTexto/releases/latest)
e dê duplo clique. Ele se instala em `%LOCALAPPDATA%\Programs\PrintTexto`, inicia com o Windows
e fica no ícone perto do relógio. Requer Windows 10 ou 11 com o idioma português.

## Arquivos

| Arquivo | O que é |
|---|---|
| `PrintTexto.cs` | Programa: bandeja, atalho, seleção na tela, instalação, Claude (opcional) |
| `Ocr.cs` | Leitura do texto (OCR do Windows "tunado" para matrículas) |
| `Atualizador.cs` | Atualização automática pelo GitHub |
| `PrintTexto.ico` / `gerar_icone.ps1` | Ícone |
| `compilar.ps1` | Gera o `PrintTexto.exe` |

## Compilar

Não precisa instalar nada: usa o compilador C# que já vem no Windows.

1. Baixe o código (botão verde **Code > Download ZIP**) e extraia numa pasta.
2. Rode `compilar.ps1` (botão direito > *Executar com o PowerShell*).
3. O `PrintTexto.exe` aparece na mesma pasta e a versão é mostrada na tela.

## Atualização automática

Cada computador procura uma versão nova **1 minuto depois de ligar e a cada 6 horas**
(ou na hora, pelo menu: botão direito no ícone > *Verificar atualizações*).
Ele baixa `https://github.com/AndreyFelippi/PrintTexto/releases/latest/download/PrintTexto.exe`,
confere se é um PrintTexto com versão maior, troca o `.exe` e reinicia sozinho.
O repositório precisa continuar **público** para os computadores baixarem sem login.

### Publicar uma versão nova

1. Em `PrintTexto.cs`, aumente o número da versão:
   `[assembly: AssemblyVersion("2.1.1.0")]` → `"2.2.0.0"` (e o `AssemblyFileVersion` igual).
2. Rode `compilar.ps1`.
3. Envie os arquivos alterados para este repositório (**Add file > Upload files**).
4. Em **Releases > Draft a new release**: tag `v2.2.0`, anexe o **PrintTexto.exe**
   (nome exatamente esse) e clique em **Publish release**.
5. Em até 6 horas todos os computadores se atualizam.

> Um `.exe` com versão igual ou menor que a instalada é ignorado.
