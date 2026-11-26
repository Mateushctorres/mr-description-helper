# MR Description Helper

*Fills in GitLab merge request descriptions with AI from the full branch diff, without ever creating the MR.
Runs locally (Chrome/Edge extension + ASP.NET Core 8 API) and writes in Brazilian Portuguese.*

Preenche a descrição de novos merge requests no GitLab usando IA, a partir do diff completo das branches.
O dev revisa e cria o MR manualmente: a ferramenta **nunca cria nada** no GitLab.

Roda inteira na sua máquina: uma extensão do Chrome/Edge e uma API local em ASP.NET Core 8. A IA é chamada
pelo **Claude Code** da sua assinatura (sem custo extra) ou, se preferir, pela API da Anthropic.

## Como funciona

1. Você clica em **Comparar branches e continuar** (Compare branches and continue) no GitLab.
2. A extensão percebe a tela de novo MR e envia o projeto e as branches para a API local.
3. A API busca o diff no GitLab e calcula fatos que a IA não precisa adivinhar: quantidade de testes por
   arquivo, projeto e filtro do `dotnet test`, namespaces testados, projetos alterados, chaves de tradução
   renomeadas e outros cards incluídos no MR.
4. A IA escreve a descrição com esses dados. As instruções exigem só fatos verificáveis no diff.
5. A extensão preenche a descrição, só se ela estiver vazia ou com o texto que o próprio GitLab colocou.
   Se você já escreveu algo, aparece o botão **Inserir descrição** e nada é sobrescrito.

**O diff é sempre completo.** Quando o GitLab recolhe o diff de um arquivo grande, a API busca as duas versões
do arquivo e calcula o diff ela mesma. MRs grandes são analisados em partes. Se algum arquivo não puder ser lido,
a API mostra um erro em vez de gerar uma descrição parcial.

O painel da extensão também mostra **avisos de revisão** que não entram na descrição: configuração de CI
alterada, arquivos que o texto não cita, commits que citam outro card, título com card diferente da branch.

```
extension/                     Extensão do Chrome/Edge (Manifest V3, JavaScript sem build)
src/MrDescriptionHelper.Api/   API local em ASP.NET Core 8, sem pacotes NuGet externos
setup.ps1                      Configura tokens (user secrets do .NET) e a configuração do time
```

## Pré-requisitos

- **Permissão para enviar o código ao provedor de IA.** Confirme a política da sua empresa antes de usar.
- Windows com PowerShell, **.NET 8 SDK** (`dotnet --list-sdks`) e Chrome ou Edge.
- **Claude Code** instalado e logado (`claude --version`; se precisar, rode `claude` e use `/login`).
- **Token do GitLab somente leitura**. Pode ser:
  - *fine-grained*: **Read** em **Code**, **Commit**, **Merge Request**, **Repository** e **Branch** para os
    projetos que você vai usar; ou
  - *legado*: escopo **`read_api`**.

  Coloque data de expiração. A permissão de **Branch** é usada para separar os arquivos quando o MR inclui
  outro card.
- Opcional: **API token do Jira**, para usar o card como contexto.

## Instalação

### 1. Configuração do time

A API só aceita projetos de um grupo configurado e usa perfis de produto (contexto, riscos típicos e
conhecimento do time) e um glossário. Tudo isso fica em `src/MrDescriptionHelper.Api/appsettings.Local.json`,
que **não vai para o Git**.

- Se o seu time já tem esse arquivo, copie para essa pasta.
- Se não tem, o `setup.ps1` cria um básico. Para montar os perfis e o glossário, veja o
  [`appsettings.Local.example.json`](src/MrDescriptionHelper.Api/appsettings.Local.example.json) e a
  seção [Perfis de produto](#perfis-de-produto).

### 2. Tokens

No PowerShell, na pasta do projeto:

```powershell
.\setup.ps1
```

Se o Windows bloquear o script, rode antes `Set-ExecutionPolicy -Scope Process Bypass`.
Os tokens ficam nos *user secrets* do .NET, no seu perfil do Windows, fora da pasta do projeto.
No fim, o script mostra o **token local**: ele liga a extensão à API.

### 3. API

Deixe um terminal aberto com:

```powershell
dotnet run --project src\MrDescriptionHelper.Api
```

Ela escuta só em `http://127.0.0.1:5179`. Teste em `http://127.0.0.1:5179/health`.

### 4. Extensão

1. Abra `chrome://extensions` (ou `edge://extensions`) e ative o **Modo do desenvolvedor**.
2. Clique em **Carregar sem compactação** e escolha a pasta `extension`.
3. Em **Detalhes → Opções da extensão**:
   - **Grupo do GitLab:** o endereço do grupo onde a extensão vai funcionar, ex.: `https://gitlab.com/meu-grupo/`.
     O navegador pede permissão para esse site; aceite.
   - **Token local:** o que o `setup.ps1` mostrou.
4. Clique em **Testar conexão** e recarregue a página do GitLab.

## Uso no dia a dia

1. Inicie a API (`dotnet run --project src\MrDescriptionHelper.Api`).
2. No GitLab, abra **Novo merge request**, escolha as branches e clique em **Comparar branches e continuar**.
3. Espere o painel no canto inferior direito. A descrição é preenchida sozinha.
4. Leia os avisos do painel, revise o texto e crie o MR.

- **Gerar de novo:** o botão do painel ignora o cache (útil depois de um push novo).
- **Branch criada a partir de outra que ainda não foi mergeada:** a descrição diz que o MR também contém o
  outro card e separa "O que mudou" por card. Se preferir um MR só com o seu card, use a branch do outro card
  como destino.
- **Editor rich text:** a extensão muda para texto simples antes de preencher, para o markdown ficar exato.
  Se nada funcionar, o texto é copiado para você colar com Ctrl+V.

**Depois de atualizar o projeto:** mudanças na API pedem reiniciar a API (Ctrl+C e `dotnet run` de novo).
Mudanças na extensão pedem clicar em **Recarregar** em `chrome://extensions` e recarregar a página do GitLab.

## Formato da descrição

- **MR com código de produção:** Resumo, O que mudou (todos os arquivos de produção citados, regras de negócio do
  código novo), Riscos e pontos de atenção (no máximo 3, só o que o diff mostra) e Como testar (passos para o QA).
- **MR só de testes:** frase fixa com a contagem exata de testes e os namespaces testados, e os comandos
  `dotnet test` com o filtro dos namespaces alterados.
- Comentários `// Comportamento atual:`, `// Defeito:` ou `// Bug:` nos testes entram nos riscos com o texto do
  próprio teste.

## Perfis de produto

No `appsettings.Local.json`, a seção `Team` diz à IA para quem ela escreve e o que sabe sobre cada produto:

| Chave | Para que serve |
|---|---|
| `Team:Name` | Quem lê as descrições, ex.: `o time de desenvolvimento da Empresa X`. |
| `Team:DefaultProductName` | Nome do produto quando nenhum perfil casa com o projeto. |
| `Team:Glossary` | Termos do código e como escrevê-los em português, um item por linha. |
| `Team:Profiles[].Match` | Trecho do caminho do projeto no GitLab, ex.: `/backend/`. Vale o primeiro que casar. |
| `Team:Profiles[].Name` | Nome do produto na descrição. |
| `Team:Profiles[].Guidance` | Contexto do produto, riscos típicos e conhecimento do time, uma linha por item. |
| `Team:Profiles[].TestsOnlyRisk` | Linha fixa de Riscos em MR só de testes. Vazio usa a linha padrão. |

Boas instruções de perfil são **fatos que o diff não mostra**: por onde uma rotina é executada (para o
"Como testar"), o que precisa ser atualizado junto no deploy, termos que o time usa. Quando uma descrição errar
por falta de contexto, acrescente uma linha ao perfil em vez de corrigir à mão.

## Configuração

Os valores padrão ficam em `src/MrDescriptionHelper.Api/appsettings.json`. Para mudar, use o
`appsettings.Local.json`.

| Chave | Padrão | Para que serve |
|---|---|---|
| `Helper:AllowedProjectPrefix` | (obrigatório) | Só projetos com esse prefixo são aceitos, ex.: `meu-grupo/meus-projetos/`. |
| `GitLab:BaseUrl` | `https://gitlab.com` | Endereço do GitLab, se for self-hosted. |
| `Llm:Provider` | `ClaudeCode` | `ClaudeCode` usa sua assinatura. `Api` usa a API paga (exige `Anthropic:ApiKey` nos user secrets). |
| `ClaudeCode:Model` | `haiku` | Troque por `sonnet` se a qualidade não bastar. Gasta mais do limite da assinatura. |
| `ClaudeCode:Command` | `claude` | Caminho completo do Claude Code, se ele não estiver no PATH. |
| `ClaudeCode:TimeoutSeconds` | `300` | Tempo máximo de cada chamada ao Claude Code. |
| `Diff:MaxCharsPerCall` | `250000` | Tamanho de diff por chamada. MRs maiores são analisados em partes, sem cortar nada. |

## Medindo o resultado

Cada geração fica em `src/MrDescriptionHelper.Api/data/generations.jsonl` (fora do Git). Para comparar o que
foi gerado com a descrição final dos MRs publicados:

```
http://127.0.0.1:5179/api/report?token=SEU_TOKEN_LOCAL
```

Em `byVersion`, por versão do gerador: `averageRetainedPercent` (quanto do texto gerado ficou),
`averageSimilarityPercent` e `publishedUnchangedPercent` (MRs publicados sem ajuste).

## Segurança

- Tokens ficam nos user secrets do .NET, nunca na extensão, no código ou no Git. A configuração do time fica no
  `appsettings.Local.json`, que está no `.gitignore`.
- A API escuta só em `127.0.0.1` e exige o token local em todas as chamadas, exceto `/health`.
- A extensão só roda no grupo do GitLab configurado e só fala com a API local.
- O token do GitLab é somente leitura. A ferramenta nunca cria nem altera nada no GitLab.
- O Claude Code roda numa pasta vazia, sem ferramentas, sem MCP, sem comandos e sem salvar a sessão: o modelo só
  lê os dados e devolve texto. O diff é tratado como dado, e as instruções mandam ignorar pedidos escritos nele.
- Antes do envio, a API remove senhas, connection strings e tokens com formatos conhecidos. É uma proteção a mais,
  não uma garantia: segredos não deveriam estar no código.

## Problemas comuns

| Sintoma | O que fazer |
|---|---|
| O painel não aparece | Confira o **Grupo do GitLab** nas opções, se a URL tem as branches (`merge_request[source_branch]`) e recarregue a página. |
| "Não consegui falar com a API local" | A API não está rodando. Inicie com `dotnet run`. |
| "Token local inválido" | O token das opções é diferente do `Helper:LocalToken`. Para ver: `dotnet user-secrets list --project src\MrDescriptionHelper.Api`. |
| "Projeto fora do escopo configurado" | O projeto não começa com `Helper:AllowedProjectPrefix`. |
| A API fecha ao iniciar | Falta `Helper:LocalToken` ou `Helper:AllowedProjectPrefix`. Rode o `setup.ps1`. |
| "O GitLab recusou o token (401)" | Token expirado ou sem permissão. Gere outro e rode o `setup.ps1`. |
| "Não deixou listar as branches" | Falta **Read** em **Branch** no token. |
| "Não consegui ler ... no GitLab" | Falta **Read** em **Code** ou **Repository** no token. |
| "O Claude Code não está logado" | Rode `claude` no terminal e faça `/login`. |
| "Limite de uso da assinatura atingido" | Os limites são compartilhados com seu uso do Claude Code. Espere a janela renovar. |
| "Projeto ou branch não encontrado" | A branch de origem ainda não foi enviada (push). |

## Licença

[MIT](LICENSE)
