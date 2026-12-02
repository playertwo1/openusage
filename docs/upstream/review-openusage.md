# OpenUsage Windows: triagem das mudanças do upstream 0.8

O fork Windows 0.2.1 está 17 commits à frente e 241 atrás da main (base `7129ab29`). [0.8.0 estável](https://github.com/robinebers/openusage/releases/tag/v0.8.0) e [0.8.1 beta.3](https://github.com/robinebers/openusage/releases/tag/v0.8.1-beta.3) são do upstream, não builds Windows deste fork.

## Aproveitar por adaptação
- [Limites de aviso/crítico #1588](https://github.com/robinebers/openusage/pull/1588): levar a configuração ao Windows sem mudar os padrões atuais nem deduplicação por janela. Primeiro testar limiar, reset e dois perfis com dados fictícios.
- [Antigravity](https://github.com/robinebers/openusage/commit/ee981593): comparar a leitura de cotas e horário de reset com fixtures anonimizadas. O Windows já tem mapeador e teste de Argon; não registrar como lacuna sem diferença observável. Omitir quaisquer mudanças de autenticação do port.

## Não trazer em bloco
O 0.8 reescreve o aplicativo macOS em Swift, muda login e JSON para esquema por conta, e remove fontes e integrações antigas. Misturar a série toda põe em risco o widget Windows, alertas, configurações e integrações existentes. Não levar resets pagos ou consumidores de credenciais na primeira rodada. Manter a main Windows e verificar widget/alerta separadamente. Licença upstream MIT; conservar créditos.
