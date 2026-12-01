# DESIGN.md · OpenUsage Android

## Direção visual
Aprovado por Rafael em 01/12/2026: AMOLED, hierarquia de Bateria/Ajustes do iOS, sem barra ou faixa de navegação no rodapé; cores por provedor e indicadores de pontinhos. O app continua Android. Não importar Apple SF Pro, SF Symbols, ícones ou capturas da Apple. Usar fonte do sistema Android, ícones próprios ou Material e componentes Compose discretos. Referências oficiais: [tipografia](https://developer.apple.com/design/human-interface-guidelines/typography), [listas](https://developer.apple.com/design/human-interface-guidelines/lists-and-tables), [Bateria](https://support.apple.com/en-la/102432).

- Fundo #000000; superfícies agrupadas #1C1C1E; divisores #38383A; texto #F5F5F7; secundário #A9A9B0.
- Codex #79BAFF (azul); Claude #FFA889 (coral); Antigravity #C2A8FD (lilás); outros com cor neutra e nome visível. Estado crítico #FFD274 com rótulo **Atenção**, não trocar a identidade cromática do provedor. Conexão confirmada #6BDA93 com texto.
- Título ~34sp, grupo ~18sp, linha ~16sp, secundário 12–14sp. Margens 20dp, agrupamentos de canto 12–14dp, sem gradientes, brilho, cartões decorativos ou rodapé artificial. Aumentar altura em escala de fonte alta; não encurtar informação vital.
- Indicador: dez círculos com passo visual regular. Cada ponto representa 10 pontos percentuais; o ponto de fronteira tem preenchimento proporcional quando a superfície suporta, ou arredondamento visual consistente no widget. Exibir o número exato sempre e ter semântica única para leitor de tela (sem anunciar dez pontos). Sem dado: “Indisponível”, sem pontinhos preenchidos. Cota zerada de uso é diferente de dado ausente.
- Pontinhos em Cotas e no widget. No detalhe, manter pontinhos como padrão para consistência; barra fina contínua não é um requisito da V1. Se houver comparação de estilos futura, não adicionar um seletor no MVP.

## Navegação
- **Cotas** é a raiz. Grupos por provedor, com uma linha por conta. Proposta inicial: 1 Codex, 2 Claude, 3 Antigravity; suportar quantidades variáveis e nomes públicos neutros. A linha inteira abre a conta; uma seta reforça a ação. Conta seguinte não herda estado, cotas ou alerta da anterior.
- Em Cotas, mostrar nome de conta, percentual, janela/agrupamento e hora de renovação quando conhecida. Para Codex/Claude, preferir a janela de sessão quando presente; senão usar uma janela identificada explicitamente. Para Antigravity, a linha pode resumir a maior leitura **atual**, identificando o grupo correspondente; detalhe lista todos, sem mesclar Gemini e Claude nem sustentar que planos diferentes compartilham limite.
- **Detalhe da conta** lista as cotas da conta (sessão, semanal, por grupo, conforme fonte). Voltar pelo rótulo “Cotas” ou pelo gesto/sistema. Com mesmo provedor ou mesmo rótulo, navegar pelo ID opaco, não pelo texto.
- **Sino → Alertas**: limites de 80% e 95% usados, permissão e histórico local recente. **Engrenagem → Ajustes**: conexão Tailscale, favoritos do widget, desconectar e apagar dados locais. Sem tocar no rodapé para navegar.
- **Widget 4 × 2**: até três favoritos de conta e janela, reordenados explicitamente. Cabeçalho abre Cotas e linha abre o detalhe correspondente. Em tela pequena ou grade diferente, limitar o espaço disponível sem truncar a informação crítica. Atualização não é instantânea.
- **Acesso inicial**: “Conectar ao PC” com URL HTTPS do host Tailscale e código de pareamento. Sem pedir credenciais do Claude, Codex ou Google.
- **Sem acesso / desatualizado**: preserve a leitura anterior com data e cabeçalho de estado. Não exibir números como atuais; não notificar com cache antigo. Usar “PC indisponível” se a causa exata não foi confirmada, não inferir que a VPN está desligada.

## Acessibilidade
Alvos mínimos 48dp, contraste validado, TalkBack com provedor, conta, janela, porcentagem e reset, foco previsível, estados também por texto. Testar a 320dp, no Galaxy S25, com fontes a 1.3× e 2×; preferir rolagem a cortar a linha. Layout sem depender de altura de imagem ou de ícones coloridos para comunicar erro.
