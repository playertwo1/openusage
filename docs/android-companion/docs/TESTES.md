# Matriz de testes e aceite

| Área | Cenário obrigatório | Esperado |
| --- | --- | --- |
| Contrato | 1 Codex, 2 Claude, 3 Antigravity | Seis IDs estáveis; grupos do Antigravity separados; aliases renomeados não mudam identidade. |
| Default | Windows aberto sem opt-in | Sem listener e sem mudança no coletor. Desligar fecha o listener e revoga o compartilhamento. |
| Autorização | Tailscale autorizado, mas sem credencial; código vencido/reutilizado; dispositivo revogado | Sem snapshot; falha segura e mensagem explícita; sem dados em logs. |
| Rede | Galaxy via Wi‑Fi/4G com Tailscale; depois Tailscale desligado e outro dispositivo sem regra | Funciona só no caso autorizado. Sem Funnel ou bind LAN. |
| Cache | PC suspenso, 503, timeout, leitura antiga, retração temporal e schema incompatível | Última leitura com rótulo de desatualizada, ou estado vazio correto. Zero não simula falta. |
| Alertas | 79 → 84 → 86 → 96; reinício; nova janela; mesmo provedor em duas contas | 80 e 95 uma vez por chave; sem aviso falso em cache. Toque abre a conta e métrica certas. |
| Semântica | 0%, 100%, null, reset desconhecido, hora depois da meia-noite | Percentual e estado corretos; horário local sem inventar renovação. |
| UI | 320dp, Galaxy S25, TalkBack, fontes 1.3×/2× | Contas, percentuais e ações acessíveis. Nenhuma barra inferior artificial. |
| Widget | Favoritos, reordenação, rotas de clique distintas, remoção de uma conta, redimensionamento | Até três conforme espaço; não trocar conta; marca de cache obsoleto; só lê cache local. |
| Regressão | App Windows fechado para bandeja, desktop encerrado, processos reiniciados | Coleta original não muda; compartilha apenas quando processo aberto e opt-in ativo. |

## Verificação sugerida
1. No kit: `python contract/validate.py` (dependência jsonschema).
2. Após implementar: execute os testes Windows pelo script existente `./script/windows.ps1 test` em Windows; no Android, rode os testes Gradle introduzidos no projeto e build debug. Não invente nomes de tasks que não existem.
3. Rode uma demonstração ponta a ponta em ambiente de teste. Faça piloto real Windows/Galaxy somente após autorização e com contas selecionadas; registre permitido/negado, permissão de notificação e comportamento com economia de bateria. O desempenho em segundo plano precisa de teste físico; emulador não garante comportamento do Galaxy.
