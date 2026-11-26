# Histórico do gerador de descrições

Cada versão muda as instruções ou as regras da API. A versão atual fica em
`src/MrDescriptionHelper.Api/GeneratorInfo.cs` e aparece no painel da extensão (ex.: `v1.9`).

**Regra:** toda mudança que altere o texto gerado sobe a versão e ganha uma linha aqui.

## Como medir

A partir da v1.9, cada descrição gerada é gravada com a versão. O relatório compara o texto gerado
com a descrição final de cada MR publicado:

```
http://127.0.0.1:5179/api/report?token=SEU_TOKEN_LOCAL
```

Em `byVersion`, para cada versão:

| Campo | O que significa |
|---|---|
| `mergeRequests` | MRs publicados com descrição gerada por essa versão |
| `averageRetainedPercent` | Quanto do texto gerado continuou no MR, em média |
| `averageSimilarityPercent` | Quão parecido ficou o texto final; cai também quando o dev acrescenta conteúdo |
| `publishedUnchangedPercent` | MRs publicados sem ajuste (similaridade ≥ 99%) |

**Critério sugerido para considerar o gerador validado:** 10 MRs seguidos na mesma versão, com
`publishedUnchangedPercent` ≥ 80% e nenhum fato errado (número, namespace, termo do domínio ou risco inventado).

## Versões

| Versão | Data | O que mudou |
|---|---|---|
| 1.0 | 06/11 | Primeira versão: extensão + API local, diff do GitLab, Claude Haiku pela API paga |
| 1.1 | 06/11 | Passa a usar o Claude Code da assinatura (sem custo extra) |
| 1.2 | 09/11 | Texto mais curto: até 250 palavras, no máximo 3 riscos, formato próprio para MR só de testes |
| 1.3 | 09/11 | Diffs recolhidos pelo GitLab passam a ser lidos pelo conteúdo do arquivo |
| 1.4 | 09/11 | Diff sempre completo: diff recalculado pela API, MRs grandes analisados em partes, erro em vez de texto parcial |
| 1.5 | 09/11 | Assertividade: contagem de testes calculada pela API, glossário do domínio, proibição de suposições sobre código fora do diff |
| 1.6 | 09/11 | Sem marcadores para preencher; projeto de testes real nos comandos |
| 1.7 | 10/11 | Sem seção de cobertura; filtro com os namespaces exatos dos testes; regra de português natural |
| 1.8 | 10/11 | Resumo com namespace de produção (pelos usings) e pasta separados; glossário: Release = lançamento |
| 1.9 | 10/11 | Namespace de produção pela declaração da classe testada no repositório; versão gravada em cada geração |
| 1.10 | 13/11 | Comportamentos marcados nos testes com "// Comportamento atual:" entram nos riscos com o texto do próprio teste; proibido descrever o que um teste registra como "comportamento esperado" |
| 1.11 | 16/11 | Helpers do projeto de testes (sem sufixo Tests) não entram na busca da classe testada; listas do diff enumeradas por completo ou não enumeradas |
| 1.12 | 23/11 | Primeira rodada com código de produção: proibido apontar como risco o que não está no diff; "Como testar" só cita telas e processos nomeados no diff, commits ou card; todo arquivo de produção precisa aparecer em "O que mudou"; `*.Designer.cs` volta a entrar no diff; painel avisa quando o MR altera a configuração de CI ou quando a descrição não cita algum arquivo alterado |
| 1.13 | 23/11 | Conhecimento do time no perfil de produto (por onde cada rotina é executada e testada, o que atualizar junto no deploy); proibido afirmar ou sugerir em que banco algo foi validado; fatos calculados de mudanças só de texto (identificador mantido) e de chaves .resx renomeadas |
| 1.14 | 24/11 | Aviso no painel quando commits citam outro card (branch empilhada ou mensagem errada); dependência quando o destino é branch de outro card; projetos alterados como fato para o aviso de deploy; mais conhecimento do time no perfil; "Como testar" sem chamar métodos; regras de negócio do código novo; limite de 450 palavras para MR de produção |
| 1.15 | 24/11 | MR que inclui outro card ainda não mergeado: a API acha a branch do outro card, separa os arquivos por card (incluindo os alterados pelos dois) e a descrição diz que o MR também contém as alterações dele, com "O que mudou" separado por card; aviso de commit com o card errado |
| 1.16 | 24/11 | Commits de merge não contam como outro card; card sem arquivos no diff não é citado; quando não dá para separar os cards, o painel explica o motivo (ex.: falta de permissão Read em Branch no token) e a descrição não comenta isso |
| 1.17 | 26/11 | Versão pública: perfis de produto, glossário, nome do time e grupo do GitLab saem do código para o `appsettings.Local.json` (fora do Git); a extensão roda só no grupo configurado nas opções |
