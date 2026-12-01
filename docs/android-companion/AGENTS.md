# AGENTS.md · instruções para implementação
Este arquivo vale para a frente Android/companion. Ao integrar ao fork, respeite o AGENTS.md raiz existente; não o substitua pelo deste kit. Leia README, DESIGN, ROADMAP, contrato e testes antes de alterar código. Inspecione a base real e registre o SHA e os componentes encontrados antes da primeira mudança.

## Invariantes
- Continuar no fork do Rafael, módulo Android separado e ponte dentro do processo Windows. Windows C#/.NET, Android Kotlin/Compose; não migrar para Rust, não usar WebView como app, não adicionar serviço residente separado.
- O Windows mantém as credenciais dos provedores. Não leia/exporte contas.dat, chaves DPAPI, tokens OAuth, cookies, e-mails, paths de usuário ou respostas brutas para o telefone. A ponte serializa somente campos do contrato, a partir do snapshot que o app Windows já consome.
- O recurso nasce desligado. Rede privada Tailscale Serve + autorização da tailnet + pareamento próprio. Sem Funnel, bind público, redirecionamento público, exceção TLS, polling direto de provedor ou push externo.
- Cada conta e janela têm identidade independente. Não preencha ausência com zero; não inferir reset/grupos; não emita alerta a partir de dado atrasado, falha, conexão restaurada com snapshot velho ou janela ambígua.
- Implementar em incrementos conforme ROADMAP. Não trocar nomes nem aparência do Windows para fazer a V1. Não instalar, parear dispositivo, editar política real de tailnet, expor porta ou executar login durante testes sem autorização específica. Não abrir PR no upstream por conta própria.

## Sequência do agente
1. Localize o coletor, a projeção de UI, o scheduler e a política de contas no Windows. Use modelos e fontes falsas se a coleta real não for possível.
2. Mantenha JSON versionado e fixtures partilhados; qualquer mudança de contrato precisa de testes nos dois lados.
3. Crie fluxo Compose com fixture e testes de navegação. Cores por provedor, pontinhos e texto sem barra inferior.
4. Só depois implemente o transporte e pareamento. Teste casos de falha e os percursos reais que o Rafael usa. Entregue comandos executados, resultados e o que ficou sem verificar.

## Definição de pronto
Testes do contrato, Windows e Android; ausência de segredos em logs e respostas; demonstração em modo simulado; checklist físico em Windows/Galaxy e Tailscale com autorização. Não declare “funcionando” se só houver build ou mockup.
