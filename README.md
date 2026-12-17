# NotaCerta - gerador de provas | por Emanuel Lucas

App desktop para Windows (C# / WPF) que gera provas em várias versões embaralhadas e as corrige por foto.
Cada versão traz um quadro GABARITO com QR Code cifrado pela senha do professor, bolinhas para o aluno
marcar e marcadores para a leitura automática.

## Baixar

Baixe o [NotaCerta.exe](https://github.com/EmanuelLucas10/notacerta/releases/latest/download/NotaCerta.exe) e abra
(Windows 10 2004 ou mais novo, 64 bits; não precisa instalar nada). O arquivo não tem assinatura digital, então o Windows
pode mostrar "O Windows protegeu o computador": clique em "Mais informações" → "Executar assim mesmo".

## Como rodar

Requer o .NET 10 SDK.

```powershell
dotnet run --project src/NotaCerta.App
```

Testes:

```powershell
dotnet test
```

Executável único para distribuir (sem exigir o .NET instalado):

```powershell
dotnet publish src/NotaCerta.App -c Release -r win-x64 --self-contained -p:PublishSingleFile=true -o publish
```

## Funções

- **Dados da prova:** instituição, logo opcional no cabeçalho, título, número de versões, 4, 5 ou outro número
  de alternativas (2 a 5) para a prova inteira, dígitos de matrícula (0 a 8) e senha.
- **Cabeçalho anexado (opcional):** uma imagem ou a primeira página de um PDF substitui todo o cabeçalho
  padrão (bordas brancas são cortadas). Também dá para colar um print.
- **Formatação:** modelos prontos (Clássico, Duas colunas, Econômico, Ampliado, Em caixas) ou ajustes à mão:
  tamanho do texto (8 a 18 pt), 1 ou 2 colunas, alternativas uma por linha / em duas colunas / na mesma linha /
  automático, espaçamento, linha entre questões e questões em quadros. O quadro GABARITO não muda.
  "Pré-visualizar" abre uma versão de exemplo com marca d'água.
- **Imagem na questão:** de arquivo ou colada (Ctrl+Shift+V), com largura ajustável; fica sob o enunciado.
- **Imagens nas alternativas:** botão 🖼 ao lado de cada uma (arquivo ou colada), com ou sem texto junto, em
  tamanho pequeno, médio ou grande.
- **Negrito, itálico, sublinhado, subscrito e sobrescrito** no enunciado, nas alternativas e nos itens: selecione
  o trecho e use os botões N, I, S, x₂ e x² (ou Ctrl+B, Ctrl+I, Ctrl+U). O campo mostra a marcação
  (`H<sub>2</sub>O`) e a prévia "Como fica na prova" aparece logo abaixo.
- **Equações** (botão "√x Equação…" ou Ctrl+E): montadas por botões ou digitadas em LaTeX, com prévia na hora.
  Com o cursor sobre uma equação, o botão a abre para editar. No texto ficam como `<eq>\frac{1}{2}</eq>`.
- **Verdadeiro ou falso:** até 10 itens por questão, cada um com a sua linha V/F no quadro do gabarito ("5a",
  "5b"…), lida pela câmera como as outras. Cada item vale uma parte igual da questão.
- **Valor das questões (opcional):** pontos de cada questão, impressos ao lado dela e somados no cabeçalho;
  "Dividir … por igual" reparte um total. A correção dá a nota em pontos e avisa quanto valem as discursivas,
  que o professor soma à mão. Sem valores, a nota continua de 0 a 10.
- **O que embaralhar:** questões, alternativas (e itens de V/F), os dois ou nada.
- **Gabarito para os alunos** (botão "Gabarito para os alunos…"): depois da prova, o professor escolhe a prova
  gerada, digita a senha e entrega o gabarito por link, página `.html` ou PDF; o aluno digita o código impresso
  na prova dele. Não há servidor: no link, as respostas vão no trecho depois do `#`, que o navegador não envia
  ao site. Quem recebe pode ver o gabarito de todas as versões. O app guarda só os QR Codes cifrados das provas
  geradas (`geradas.json`); provas geradas antes desta função não aparecem na lista.
- **Banco de questões** (`banco.json`, separado da prova): cada questão tem disciplina e conteúdo. A janela
  "Banco de questões" filtra por disciplina, conteúdo e tipo, pesquisa em todo o banco sem diferenciar
  acentos (aspas para frase exata), classifica e exclui em lote, adiciona as marcadas à prova, guarda as
  questões da prova, importa (PDF, Word, fotos ou .json) e exporta. Ao salvar uma questão com "Guardar no
  banco", a cópia do banco é atualizada.
- **Adicionar todas as questões ao banco** (ao lado de "Esvaziar prova…"): pergunta a disciplina (e, se
  quiser, o conteúdo) e guarda todas as questões da prova no banco, sem duplicar as que já estão lá. Dá para
  manter a disciplina das questões que já têm uma.
- **Montar prova com o banco** (na janela do banco): uma linha por disciplina/conteúdo com quantas questões
  há; você escolhe quantas quer de cada uma (ou "Todas"), filtra por tipo, e o NotaCerta sorteia sem
  repetir, substituindo a prova atual ou acrescentando a ela. Pode evitar as questões que já estão na prova.
- **Questões objetivas, de verdadeiro ou falso e abertas.** As abertas vão para o fim da prova, com o número de linhas escolhido, e
  não entram no gabarito de bolinhas (são corrigidas à mão; a nota automática cobre só as outras).
- **Gabarito para leitura óptica:** quatro quadrados pretos nos cantos com a linha do nome, as bolinhas em
  colunas de até 30 questões (até 90 com 5 alternativas; 60 com matrícula de 7–8 dígitos) e, se escolhido,
  a matrícula em bolinhas. O QR Code fica fora dos quadrados, à esquerda, com "GABARITO" e a instrução
  embaixo. O QR é só numérico e curto: 20 questões cabem em 29×29 módulos (antes 49×49), com correção de
  erro no nível máximo (H), então resiste melhor a falhas de impressão. Provas impressas antes desta versão
  continuam sendo lidas.
- **Nome do aluno lido automaticamente:** na correção, a linha do nome é endireitada e lida pelo Indra OCR
  (um processo fica aberto com os modelos carregados; cada nome leva décimos de segundo). O app lê três versões
  da imagem, combina as leituras palavra a palavra e corrige acentos, maiúsculas e letras trocadas com uma
  lista de nomes brasileiros comuns. Com a **lista da turma** (botão "Lista da turma…", colada ou importada de
  .txt/.csv, com matrícula opcional), o nome vira o nome exato da lista; com matrícula na lista, as bolinhas
  da matrícula já identificam o aluno. Na tabela: ✓ seguro, ? confira, ✎ digitado. O nome também aparece no
  celular. Sem o Indra, usa o OCR do Windows (fraco em letra cursiva). O app acha o Indra instalado pelo
  botão "Instalar o Indra OCR…" ou instalado à mão (`pip install indra-ocr`, inclusive com `--user`, pipx ou
  qualquer pasta do PATH).
- **Realce de contraste na leitura:** o celular pede à câmera mais contraste e nitidez (quando o aparelho
  permite) e aplica um filtro de contraste na imagem mostrada e enviada. No PC, se os quadrados pretos não
  aparecem de primeira, a leitura compensa a iluminação em volta de cada um (sombra, pouca luz, reflexo,
  impressão desbotada) e tenta de novo; as bolinhas são comparadas com o papel logo ao redor, então uma
  sombra sobre parte do gabarito não vira marcação.
- **Correção pela câmera do celular** (botão "Corrigir provas"): o app mostra um QR Code; no celular, a
  página pede a senha das provas (digitada no celular, nunca salva) e liga a câmera sozinha. Os quadros vão
  para o PC, que procura o QR e os 4 quadrados; a prova é corrigida quando duas leituras seguidas dão o mesmo
  resultado. O celular mostra a nota, os acertos questão por questão e o quadro anotado, com os botões
  "Próxima prova" (volta à câmera) e "Ler esta de novo" (descarta e lê outra vez). A mesma folha não é
  contada duas vezes sem confirmação ("É outra folha: corrigir"). Toda a leitura acontece no PC: QR,
  alinhamento, bolinhas, matrícula e recorte do nome escrito. No PC, a tabela recebe cada resultado, com
  nome editável e exportação em CSV.
  O navegador só libera a câmera ao vivo em link https (o da Cloudflare). Pelo link da rede local, ou se a
  câmera for negada, a página volta ao modo de fotos (tirar ou escolher várias, com a senha no celular).
  Fotos escolhidas no próprio computador pedem a senha numa janela.
- **Importar questões** de PDF, Word (.docx), LibreOffice (.odt), texto ou fotos (também pelo celular).
  PDF e DOCX com texto digital são lidos direto; fotos e PDFs escaneados passam pelo Indra OCR, ou pelo OCR
  do Windows quando o Indra não está instalado. O texto reconhecido pode ser corrigido antes de importar.
  O analisador reconhece "1." / "1)" / "Questão 1", alternativas "a)" / "(a)" / "A." / "A -" e também
  várias na mesma linha ("A) Exemplo B) Exemplo2", "A)1 B)2", "(a) x (b) y"), desde que as letras sigam em
  ordem; "A." no meio de uma frase ("vitamina A. Depois…") não é cortado. A resposta pode vir marcada com
  "(X)", "*", "✓", "Resposta: B" ou um bloco "Gabarito: 1-A 2-C".
- **Importar o cabeçalho junto:** ao ler um arquivo ou foto, abre uma janela com as páginas para recortar o
  cabeçalho arrastando o mouse, como no recorte de tela do Windows (dá para desligar ou reabrir pelo botão
  "Recortar cabeçalho…"). Funciona com fotos, imagens, PDF, texto e Word/LibreOffice; para .docx/.odt as
  páginas são geradas pelo Microsoft Word ou pelo LibreOffice instalado no PC.
- **Atualizar** (botão no alto, ao lado do nome): procura a última versão nas Releases do GitHub. Se houver uma
  mais nova, baixa o `NotaCerta.exe`, confere o SHA-256 informado pelo GitHub, troca o arquivo no mesmo lugar e
  reabre o app. Só no executável único; a prova e o banco não são alterados. Para publicar uma versão, aumente
  `<Version>` em `NotaCerta.App.csproj` e crie a Release `vX.Y.Z` com o arquivo `NotaCerta.exe`.
- **Reiniciar tudo** (abaixo de "Tema escuro"): pede confirmação, guarda antes uma cópia em
  `copias\reinicio-AAAAMMDD-HHMMSS` e apaga a prova atual; o banco de questões só é apagado se marcado.

## Conexão com o celular

O servidor roda dentro do app. Para funcionar em qualquer rede (inclusive dados móveis), o app abre um
túnel gratuito da Cloudflare (`cloudflared.exe`, baixado uma vez para `%LOCALAPPDATA%\NotaCerta` após
confirmação, com a assinatura digital da Cloudflare conferida). O link tem um código aleatório de 128 bits
e só vale enquanto a janela estiver aberta. Sem internet, ou se a Cloudflare recusar, o app usa a rede
local (o celular precisa estar no mesmo Wi-Fi).

A Cloudflare limita a criação de links temporários: abrir muitos seguidos pode dar o aviso
"a Cloudflare limitou a criação de links temporários"; basta esperar alguns minutos.

## Site de correção (versão web)

`src/NotaCerta.Web` é um site só para **corrigir**, que roda inteiro no navegador do celular (Blazor
WebAssembly, com o mesmo código de leitura e de cifra do app). Não precisa do PC ligado, de túnel nem do
mesmo Wi-Fi, e a senha, as fotos e as notas não saem do aparelho.

- **Câmera:** digite a senha, aponte para o gabarito e a folha é lida sozinha (duas leituras iguais
  seguidas); "Próxima prova" volta para a câmera. Sem câmera ou sem permissão, use "Corrigir por fotos".
- **Aluno:** com a lista da turma (matrícula; nome) e a matrícula marcada em bolinhas, o nome entra
  sozinho. O nome escrito à mão também é lido no aparelho, quando o professor toca em "Ler o nome escrito"
  na tela da nota (só então, para a correção ficar rápida). Ao abrir, o site baixa sozinho, em segundo plano,
  o reconhecedor de letra à mão do Indra OCR (`rec_hw.onnx`, do Hugging Face, versão fixa) e o ONNX Runtime
  Web (jsDelivr): ~20 MB só na primeira vez, guardados no navegador; depois funciona sem internet. O C#
  (`Servicos/LeitorNome.cs`) prepara a linha como o Indra (`crop_line`, janela 3) e `NomesAlunos.Escolher`
  decide o nome, como no PC; o `js/nome.js` roda o modelo. Nos 14 nomes do teste do PC acertou todos, com e
  sem lista. O modelo tem a licença datalab-openrail-m (créditos e restrições em "Como usar" no site).
- **Resultados** ficam guardados no navegador do aparelho e saem em CSV (Excel/Planilhas). Cada celular tem
  os seus; para juntar, exporte o CSV de cada um.
- Lê as provas do formato atual e as do formato antigo.
- **Instalar como app:** na primeira visita pelo celular, o site convida a instalá-lo. No Android (Chrome) é um
  toque em "Instalar agora"; no iPhone/iPad mostra o caminho Compartilhar → Adicionar à Tela de Início. Depois
  fica no botão "Instalar como app" da tela inicial. No iPhone, o app instalado tem resultados separados do Safari.

**Publicado no Netlify (grátis):** https://notacerta10.netlify.app/
1. No Netlify: Add new project → Import an existing project → GitHub → este repositório. Tudo vem do
   `netlify.toml`: ele instala o .NET 10, compila e publica `saida/wwwroot`.
2. Em Project configuration → Change project name, use `notacerta10` (`notacerta` já era de outra pessoa).
3. Cada envio para a branch `main` que mexa em `src/NotaCerta.Web` ou `src/NotaCerta.Core` publica de novo.

Outras hospedagens estáticas (Cloudflare Pages, Vercel, GitHub Pages) também servem: publique com
`dotnet publish src/NotaCerta.Web -c Release -o saida` e envie a pasta `saida/wwwroot`; se o site não
ficar na raiz do domínio, troque `<base href="/" />` no `index.html` pelo caminho dele.

Para testar no PC: `dotnet run --project src/NotaCerta.Web` (a câmera só funciona em `localhost` ou https).

## Indra OCR

O botão "Instalar o Indra OCR…" cria um ambiente Python em `%LOCALAPPDATA%\NotaCerta\indra` e roda
`pip install indra-ocr` (os modelos, ~76 MB, são baixados no primeiro uso). Precisa do Python 3.10+ comum;
a versão "free-threaded" (`python3.14t`, que o `py` pode abrir por padrão) não tem as bibliotecas
necessárias e é ignorada. A variável `NOTACERTA_INDRA` aponta para outro `indra-ocr.exe`.

## Estrutura

| Pasta | Conteúdo |
|---|---|
| `src/NotaCerta.Core` | Modelo, embaralhamento, cifragem do gabarito, layout e PDF (QuestPDF), leitura de QR (ZXing) e das bolinhas, correção, importação e OCR |
| `src/NotaCerta.Celular` | Servidor web para o celular (ASP.NET Core embutido), página do celular e túnel da Cloudflare |
| `src/NotaCerta.App` | Interface WPF |
| `src/NotaCerta.Web` | Site de correção (Blazor WebAssembly), usa os arquivos de leitura e cifra do Core |
| `tests/NotaCerta.Tests` | Testes xUnit: PDF, leitura de fotos simuladas (girada, inclinada, com sombra e ruído), importação, servidor e túnel |
| `assets/icone` | Desenho do ícone em SVG (normal, simplificado para 16–32 px e "maskable" para o celular) e o `gerar.py`, que cria o `.ico` do app e os ícones do site |

Para mudar o ícone, edite os SVGs e rode `python assets/icone/gerar.py` (precisa do Pillow e do Chrome ou do Edge).

A variável `NOTACERTA_DADOS` troca a pasta dos dados (`%APPDATA%\NotaCerta`), útil para testes.

Os testes do túnel e do Indra só rodam quando `NOTACERTA_CLOUDFLARED` e `NOTACERTA_INDRA` apontam para os
executáveis.

## Segurança do gabarito

O QR guarda só algarismos: um número que, em bytes, é versão, ID, layout (questões, alternativas e
dígitos de matrícula), uma etiqueta de 8 bytes e as respostas empacotadas e cifradas. A cifra é uma
construção SIV com HMAC-SHA256 e chaves de PBKDF2-SHA256 (150 mil iterações, ID como sal). O layout fica
visível para a leitura das bolinhas, mas é autenticado. Senha errada ou código alterado são recusados.
A senha nunca é salva. Provas com verdadeiro ou falso ou com valores usam um código um pouco maior (NC5), que versões
antigas do app recusam; as demais continuam no formato anterior (NC4). Códigos antigos (`NC3:…`, AES-256-GCM) continuam sendo lidos.

## Limitações

- Provas geradas pelas versões anteriores (formatos NC2 e Python) não são lidas pela correção automática.
- A biblioteca de PDF (QuestPDF) usa a licença Community: gratuita para pessoas físicas e empresas com
  faturamento anual abaixo de US$ 1 milhão.
