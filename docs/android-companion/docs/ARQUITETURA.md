# Arquitetura e operação

```text
Coletores existentes no OpenUsage Windows
  → snapshot local já usado na UI WPF
  → projeção Companion V1 em C# (allowlist de campos, opt-in)
  → HTTP local em 127.0.0.1
  → Tailscale Serve / HTTPS privado / política da tailnet
  → Kotlin: cache → Compose, WorkManager, Glance e notificações locais
```

## Windows
Reaproveitar a projeção de cotas e o ciclo de coleta. O [guia do fork](https://github.com/playertwo1/openusage/blob/main/docs/windows.md) descreve ciclos de cinco minutos e preservação das últimas leituras bem-sucedidas. O cliente móvel não inicia coleta nos provedores. “Atualizar” no Android só consulta o snapshot do PC. Quando a janela WPF fecha para a bandeja, o processo continua; ao sair do OpenUsage, o compartilhamento para. Opt-in específico em Ajustes e a seleção de contas compartilhadas; padrão desligado. Exportar ID aleatório persistente por conta compartilhada, não derivado de e-mail/OAuth. Usar rótulos neutros por padrão (“Conta 1”), sem importar nome sensível. Validar o filtro de contas antes de criar o DTO.

## Transporte e pareamento propostos
- Listener apenas em IPv4 loopback (exemplo de desenvolvimento: 127.0.0.1:18736). Sem bind na LAN, CORS, rotas de arquivo, proxy genérico ou rotas de controle. Responder só rotas do contrato. Sem dados sensíveis no log, em query string ou código QR persistido.
- O usuário configura o [Tailscale Serve](https://tailscale.com/docs/features/tailscale-serve) para entregar HTTPS da tailnet ao loopback. Restringir o telefone autorizado com a [política efetiva](https://tailscale.com/docs/features/access-control/grants/grants-explained); permissões existentes são aditivas, então verificar acesso real, não presumir que adicionar uma regra estreita remove uma regra ampla. Pareamento no app é uma segunda proteção. Não usar Funnel, abrir porta no roteador ou desabilitar validação TLS.
- Pareamento V1: desktop exibe código aleatório temporário de uso único, validade 5 min, somente após ação do usuário. Limitar tentativas e invalidar o código após cinco falhas ou primeiro sucesso (comparação em tempo constante; uma única sessão pendente). Servidor gera credencial aleatória própria com pelo menos 256 bits. Guardar verificador no desktop protegido pelo mecanismo local existente, e credencial no Android com criptografia ancorada no Android Keystore. “Revogar” invalida no PC; “Desconectar” no celular limpa credencial, cache, favoritos e widget. Nunca confundir credencial de pareamento com tokens de provedor.
- Cliente só aceita origem HTTPS válida configurada pelo usuário para o host da própria tailnet, sem fallback HTTP/Internet pública, sem redirecionamento para outra origem e sem credencial em logs ou relatório. Usar confiança TLS do sistema: sem certificados aceitos à força. A faixa de IP por si só não prova autorização.
- Em PC compartilhado, assumir que software no mesmo contexto de usuário pode comunicar-se com loopback; não prometer proteção contra comprometimento local. O desktop não distribui identidades de provedor nem lê segredos adicionais para esta função.

## Android
Compose nativo sobre ViewModel/repositório. Usar SQLite/Room ou armazenamento local equivalente para última leitura e diário de avisos; preferências DataStore quando adequado. Armazenamento local, sem backup de credencial. Consulta imediata ao abrir e por gesto/botão, com cancelamento, timeout curto e sem chamadas paralelas desnecessárias. Pedir permissão de notificações no momento de ativar avisos; consulta manual continua se negar.

[WorkManager](https://developer.android.com/reference/androidx/work/PeriodicWorkRequest) faz checagem periódica com intervalo mínimo de 15 min e execução não exata; Doze, bateria e disponibilidade do PC podem atrasar. Evitar despertar agressivo, serviço em primeiro plano permanente e promessa de tempo real. [Glance](https://developer.android.com/develop/ui/compose/glance) lê o mesmo cache; não cria outra agenda de rede. Sem serviço de push externo. Rotas da Activity navegadas pelo ID validado; se a conta saiu, abrir Cotas com aviso.

## Diagnóstico e operação
Estado por leitura: atual, desatualizada ou indisponível. PC sem resposta e falta de dados são estados diferentes. Usar código de erro sanitizado e mensagens úteis; suportar relógio injetável. Renovação em UTC no contrato, hora local na interface; exibir fuso quando relevante. Não assumir que o horário previsto expirado significa cota disponível.
