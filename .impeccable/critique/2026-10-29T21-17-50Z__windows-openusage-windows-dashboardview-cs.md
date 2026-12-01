---
target: Overview e mini widget do OpenUsage Windows nas capturas reais do usuário
total_score: 11
max_score: 28
na_heuristics: 5,9,10
p0_count: 0
p1_count: 2
target_identity: "file:C:\\Users\\notefael\\projetos\\openusage\\Windows\\OpenUsage.Windows\\DashboardView.cs"
target_fingerprint: "sha256:b49cf0d208722f7cea1657ff222b4e1e02e0610dd6f08dd34ed3ac3fe83c62e9"
target_path: "C:\\Users\\notefael\\projetos\\openusage\\Windows\\OpenUsage.Windows\\DashboardView.cs"
timestamp: 2026-10-29T21-17-50Z
slug: windows-openusage-windows-dashboardview-cs
---
# Crítica Visual do OpenUsage para Windows

Método: revisão de design de aplicativo nativo, baseada nas duas capturas do usuário e no código atual. O detector HTML/CSS não se aplica. Sem interação ao vivo ou alterações no aplicativo.

## Veredito

O maior problema é a informação essencial comprimida. Nomes e mensagens cortados fazem a interface parecer inacabada; os controles ocupam muito espaço e os dados disputam uma área pequena. As capturas reais do usuário são a evidência prioritária, acima das capturas de demonstração.

## Pontuação Heurística Provisória

Escala 0–4, limitada à evidência disponível. Não é uma avaliação completa das funcionalidades.

| Heurística | Nota | Evidência |
|---|---|---|
| Visibilidade do estado | 1 | Traços, pontos e mensagens truncadas deixam o estado ambíguo. |
| Linguagem e mundo real | 2 | Percentuais ajudam, mas siglas e mensagens incompletas exigem interpretação. |
| Controle do usuário | 2 | Filtros e alternância usado/restante estão visíveis; interação não foi executada. |
| Consistência | 2 | Paleta coerente, mas muitos tratamentos visuais para a mesma métrica. |
| Prevenção de erros | n/a | Formulários não fazem parte das capturas avaliadas. |
| Reconhecimento | 1 | Identificação das contas cortada; siglas do widget precisam ser memorizadas. |
| Eficiência e adaptação | 2 | Acesso rápido existe, mas a janela estreita perde conteúdo essencial. |
| Estética e simplicidade | 1 | Excesso de indicadores e de controles no topo; hierarquia fraca. |
| Recuperação de erros | n/a | Não houve teste de erro ou recuperação ao vivo. |
| Ajuda e documentação | n/a | Documentação e ajuda não foram avaliadas nesta revisão visual. |
| Total | 11/28 | Sete heurísticas avaliadas. |

## Pontos Fortes

- Identidade do OpenUsage e marcas dos provedores já estão presentes.
- Grafite com violeta e ciano é uma base consistente.
- Filtros e widget têm utilidade para consulta rápida.

## Prioridades

### P1 — Identificação das contas está sendo cortada

A captura mostra trechos como “Ac”, “Last”, “Run” e “Gen”, e nomes das contas quase desaparecem.
DashboardView.Rings.cs reserva colunas fixas de 28, 72, 84 e 10 unidades; a identificação fica com a sobra.
MainForm usa larguras nominais de 440/400, enquanto a escala do conteúdo também depende do Windows.
A causa deve ser confirmada em execução com DPI real, mas a fragilidade do arranjo já é comprovada no código.

A correção é garantir espaço mínimo ao nome e migrar os dados para uma segunda linha quando faltar largura.
Validar a janela real a 100%, 125% e 150% de escala, e não apenas uma captura WPF sintética.

### P1 — Indicadores redundantes tornam a leitura trabalhosa

A mesma utilização aparece em anel, percentual e barra; estrelas, pontos, logotipos e setas acrescentam competição.
Um anel de sessão e um anel semanal muito pequenos têm pouca precisão visual.

Manter nome do provedor/conta, percentual e barra por janela. Remover os anéis do resumo padrão.
Deixar projeção, histórico e explicações na expansão da conta, preservando a ordem salva.

### P2 — Hierarquia da janela privilegia os controles

Cabeçalho, navegação e dois grupos de filtros têm muito peso. A lista central fica densa e existe uma área vazia grande abaixo dela.
O rodapé perde o texto por truncamento.

Reduzir o cabeçalho e a navegação, simplificar os filtros e ajustar a altura à quantidade de contas, limitada à área útil da tela.
Usar estado curto no rodapé, como “Atualizado às 14:32”, com detalhes acessíveis pela própria tela.

### P2 — O mini widget exige memória e esforço visual

C1, C2, Cx e Gk não identificam claramente os provedores. As barras são pequenas e os pontos amarelos não explicam a condição.
MiniWidgetView fixa células em 28 unidades e rótulos em tamanho 9.

Usar ícone real com nome curto legível, permitir largura adequada e mostrar uma métrica prioritária por conta.
Explicar condições no flyout existente e diferenciar ausência de dados de utilização zero.

### P2 — Estados e cores precisam de linguagem mais clara

A cor amarela atrai muita atenção sem uma explicação legível. Um traço pode significar falta de dados, carregamento, erro ou métrica não aplicável.

Violeta e ciano podem continuar identificando as janelas; texto curto deve comunicar o estado.
Separar “Atualizando”, “Indisponível” e “Não informado pelo provedor”. Usar destaque de alerta quando houver algo que o usuário precise perceber.

## Referências Visuais Pesquisadas

### Raycast para Windows

Painel compacto com linhas legíveis e ações secundárias discretas. Usar como referência para proporção e densidade.
Fonte: https://www.raycast.com/blog/a-technical-deep-dive-into-the-new-raycast
Imagem oficial: https://www.raycast.com/uploads/blog-technical-deep-dive-new-raycast/raycast-2-windows.png

### Linear

Hierarquia que faz a navegação recuar para que o conteúdo seja o foco; separações e cabeçalhos consistentes.
Fonte: https://linear.app/now/behind-the-latest-design-refresh
Imagem de produto: https://cdn.sanity.io/images/ornj730p/production/19d0c2f1f3b54852810ea0c6a148a84b40fd3fd7-3424x1920.png?auto=format&w=1800

### Microsoft PowerToys

Referência Windows para grupos de configurações, rótulos e estados claros.
Fonte: https://learn.microsoft.com/en-us/windows/powertoys/general
Imagem oficial: https://learn.microsoft.com/nb-no/windows/images/pt-general.png

As referências servem a princípios específicos; não existe um ranking objetivo de “melhores interfaces”.

## Direção Recomendada

Um monitor pessoal de limites: calmo, legível e compacto.
Janela padrão um pouco mais larga, cabeçalho discreto, nome da conta sempre identificável, uma barra por janela e detalhes sob demanda.
No modo estreito, adotar duas linhas em vez de cortar informação.
No widget, priorizar reconhecimento imediato em vez de siglas e microbarras.

## Personas e Riscos

- Consulta rápida durante programação: a repetição dos indicadores aumenta o tempo para localizar a conta.
- Pessoa com escala Windows ampliada: nomes e mensagens são os primeiros a desaparecer.
- Primeira utilização: siglas e pontos sem explicação tornam o widget opaco.

## Sequência Sugerida

1. Corrigir largura efetiva/DPI e truncamento na janela real.
2. Redesenhar a linha da conta e simplificar o widget.
3. Polir tipografia, espaçamento, contraste e estados depois de validar o conteúdo.

## Decisão Para a Próxima Etapa

Escolher entre painel compacto, confortável (recomendado) ou amplo.
Esta etapa entrega crítica e referências; não implementa outra versão.
