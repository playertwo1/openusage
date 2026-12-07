# OpenUsage Windows em português do Brasil

## Objetivo
Deixar a interface Windows em PT-BR, começando por **Configurações → Geral → Iniciar com o Windows**, que já existe e hoje aparece como “Launch At Sign-In”. Traduzir sem reimplementar a inicialização automática; o ajuste continua respeitando o valor configurado.

## Escopo
- Adicionar **Idioma** com “Automático (Windows)”, “Português (Brasil)” e “English”. Automático seleciona PT-BR em sistema pt-BR e inglês como fallback; seleção explícita prevalece e persiste. Se a versão precisar reiniciar para aplicar, informar claramente, sem fechar o app por conta própria. Não trocar idioma do Windows, remover contas ou mudar cotas/alertas.
- Centralizar as strings da interface Windows em recursos en/pt-BR, sem duplicar a UI. Cobrir painel principal, janela mini, menu da bandeja, configurações, contas e pareamento, avisos, diálogos e erros comuns. Preservar nomes oficiais dos provedores, marca, aliases escolhidos pelo usuário e nomes técnicos de diagnóstico. Não traduzir IDs, caminhos, parâmetros do roteador, URLs ou campos de snapshot. Android, macOS e CLI ficam fora.
- Revisar termos: Settings → Configurações; General → Geral; Launch At Sign-In → **Iniciar com o Windows**, descrição “Ao entrar na sua conta do Windows, o OpenUsage fica na bandeja”; “5h” → “5 horas” onde couber; “weekly” → “semanal”; “30% left” → “restam 30%”. Distinguir percentuais usados/restantes, dados antigos e indisponíveis. Formatar datas/horas e plural conforme idioma de exibição, sem alterar formatos persistidos ou regras de renovação.
- Pontos de partida: `Windows/OpenUsage.Windows/ShellView.Settings.cs` (a opção existe inclusive no [tag v0.2.4](https://github.com/playertwo1/openusage/blob/windows-v0.2.4/Windows/OpenUsage.Windows/ShellView.Settings.cs#L67-L74)), `ShellView.cs`, `UsageAlertTracker.cs`; inventariar demais textos de bandeja, menus e painéis. Preservar layout e tema atual, considerando frases maiores em português.

## Aceite
1. Em Windows PT-BR, instalar ou iniciar uma cópia de teste: Configurações → Geral mostra “Iniciar com o Windows”. Em perfil de teste, alternar e verificar o mesmo comportamento antes/depois. Mudar idioma nunca liga nem desliga a inicialização.
2. Alternar PT-BR/English/Automático, reabrir e conferir persistência; checar desktop sem português e recurso ausente (fallback legível). Não depender de região ou idioma do Android.
3. Verificar visualmente painel, mini, bandeja, tela vazia, erro e notificação de cota com 5 horas e semanal, a 100% e 125% de escala. Garantir que nenhum rótulo corta, que a navegação continua correta e que nomes de contas e marcas não foram alterados.
4. Rodar os testes Windows em `Windows/OpenUsage.Windows.Tests/` e acrescentar cobertura para seleção/fallback, chaves obrigatórias, rótulos de cotas e configuração de inicialização preservada. Registrar teste manual como não executado até haver evidência.

PR de especificação. Sem código, instalação, release ou mudança no notebook.
