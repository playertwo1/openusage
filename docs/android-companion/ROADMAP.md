# Roadmap · OpenUsage Android

| Marco | Entrega | Gate antes de avançar |
| --- | --- | --- |
| M0 · Base | Inspecionar main do fork e fixar SHA, confirmar modelos/IDs no Windows, layout do módulo Android e fluxo de compatibilidade. | Capturar um snapshot **fictício** a partir da projeção existente. Mapear 2 Claude e 3 Antigravity sem agrupamento por nome. |
| M1 · Protótipo navegável | Módulo Android com Cotas, detalhe, Alertas, Conexão e preferências simuladas. | Compilar, screenshots em dois tamanhos, clique da Conta 2 abre só ela, TalkBack e volta funcionam. Sem rede real. |
| M2 · Ponte privada | Exportação mínima no processo Windows, HTTP somente loopback, opt-in, pareamento/revogação e Tailscale Serve. | Teste de schema compartilhado; caminho funciona em tailnet de teste; negar cliente sem autorização, negar origem fora de tailnet; desligar recurso fecha porta e revoga sessões. |
| M3 · Cache e alertas | Checagem ao abrir/atualizar, WorkManager, cache e alertas locais. | Off-line, retomada, permissões negadas, leitura atrasada, limites 80/95 e deduplicação com reinício; nenhum alerta falso ou chamada direta a provedor. |
| M4 · Widget | Glance 4 × 2, até três favoritos, link para conta certa, indicação desatualizada. | Testar launcher Samsung, tamanho reduzido, remoção de conta, PC fora e toque na linha. |
| M5 · Piloto | APK de teste, guia passo a passo e validação física no Windows e Galaxy. | Desktop continua íntegro; acesso via Wi‑Fi e dados móveis com Tailscale; inacessível fora dele; uso diário documentado. |

**MVP = M0–M5.** Pós-MVP: tendências/histórico visível, escolha de porcentagem usada/restante, widget 2 × 2, Wear OS. Nenhum deles bloqueia a V1.
