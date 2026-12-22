# Contrato proposto · versão 1

Não há API Windows equivalente confirmada/documentada no fork atual. Este é um novo contrato de leitura; não copiar endpoints do port Tauri.

| Rota | Resposta | Regras |
| --- | --- | --- |
| POST /companion/v1/pair | 200 + credencial própria | Só com opt-in e código descartável emitido via UI Windows. Limites de tamanho e tentativas. |
| GET /companion/v1/snapshot | 200 JSON | Authorization: Bearer da ponte. Nunca usar credencial de provedor. |
| Demais métodos e caminhos | 404/405 | Sem operações remotas. Desligado: socket fechado. |

401 para credencial ausente/invalidada; 429 para tentativas excessivas; 503 se o processo não tem snapshot inicial. HTTP 200 sem contas significa nenhuma conta compartilhada, não uma falha de rede. JSON com UTF-8; rejeitar resposta excessiva (proposta: 256 KiB); falha no schema não apaga o cache; não persistir corpo bruto em caso de erro. Respostas do pareamento com Cache-Control: no-store. Nenhum endpoint deve redirecionar. Versão maior desconhecida não notifica e avisa incompatibilidade.

## Campos e semântica
- schemaVersion=1 e generatedAt informa quando o PC montou a resposta, não quando cada cota foi observada.
- staleTtlSeconds (opcional na raiz) informa o TTL de frescor calculado pelo host Windows em segundos conforme o intervalo de atualização configurado: inteiro positivo (ex.: `2100` para atualização a cada 30 min, com margem acima do intervalo), `null` no modo manual (desativa expiração apenas por idade no cliente, preservando `unavailable`, estado offline, `status: "stale"` do host e tolerância de clock skew de 60 s), ou omitido (fallback para o TTL padrão de 20 min, mantendo compatibilidade com versões anteriores). O cliente rejeita valores negativos, zero ou não inteiros e limita inteiros positivos a um teto seguro (24 h).
- accounts[].accountId é opaco e único neste host; provider é ID estável; label é neutro. Pode conter duas contas com mesmo rótulo.
- limits[].metricId é estável por conta e métrica; kind=session, weekly, group ou other. label exibe nome real retornado/normalizado pelo Windows. Sem inventar período ou agrupar dois pools diferentes.
- usedPercent é número 0–100 ou null. Inverter percentual restante conhecido apenas uma vez, no adaptador Windows; nunca chamar contagem de créditos de percentual sem denominador conhecido. Sem dado é null e status unavailable.
- observedAt é o instante da observação do provedor mantido pela fonte local; resetsAt é a renovação reportada ou null. Não atualizar observedAt ao reempacotar cache. Um resultado mais antigo não substitui um mais novo. Cliente reavalia a validade do snapshot de acordo com observedAt e estado de conexão; para a V1, usar TTL padrão de 20 min, parametrizável em teste, sem emitir alertas a partir de stale/unavailable ou de leitura com timestamp inconsistente. O desktop pode marcar stale antes.
- windowId identifica uma janela verificável, estável entre leituras da mesma janela; não criar UUID por atualização. Usar identidade da fonte quando existir; derivar apenas de limites/projeção de reset confiável e sem tratar pequenos ajustes de horário como uma janela nova. Se incerto, null e sem alertar por janela; ainda exibir o uso.
- O schema local usa campos estritos para impedir vazamento. O receptor pode ignorar campos desconhecidos da mesma versão na leitura, mas o produtor e CI devem emitir só a lista permitida.

## Alertas
Chave de deduplicação persistida: (host, accountId, metricId, windowId, faixa). Se a primeira leitura atual e verificável já estiver acima de uma faixa, avisar uma vez pela maior faixa atingida (não gerar dois avisos juntos); marcar faixas inferiores como cobertas naquela janela. Depois avisar só ao alcançar faixa superior ainda não coberta. Sem novo aviso por reinício, retorno do Tailscale ou pequenas oscilações. Janela comprovadamente nova permite novos avisos. Aplicar retenção limitada de chaves, sem perder janelas ativas. Ações de toque para a mesma conta/métrica exata. Alertas não saem se permissão do Android estiver negada.

Exemplos em [contract/fixtures](../contract/fixtures/); schema em [snapshot.schema.json](../contract/snapshot.schema.json).
