# U1 — Segurança, Rede e Retry de Grants Claude

**Estado:** Não iniciada. **Checkpoint:** CP1. **Índice:** [UPSTREAM-SYNC](../UPSTREAM-SYNC.md).

**Resultado:** Preferências adulteradas não redirecionam logins/chaves, falhas sem conectividade não marcam contas como erro e a leitura inicial de reset grants do Claude tem retry seguro.

**Pré-requisito:** CP0 aprovado.

## Subfases
- [ ] **U1.1** Validar domínios e URLs de provedor na fronteira antes de enviar credenciais ou iniciar OAuth, garantindo que preferências alteradas no disco não redirecionem logins ou chaves (base `d3ae1ea8`).
- [ ] **U1.2** Distinguir ausência de rede/conectividade de falha de autenticação/API no refresh, tentando novamente sem marcar a conta com erro persistente (base `24a761fc`).
- [ ] **U1.3** Claude reset grants: não cachear falha transitória na primeira leitura (aplicar retry respeitando rate limit) e preservar os tipos de grant no cache (bases `cbb3bf74`, `647ff126`).
- [ ] **U1.4** Adicionar testes de regressão para URL/domínio inválido, refresh offline e falha transitória seguida de sucesso nos grants do Claude.

## Aceite (CP1)
- `./script/windows.ps1 test` passa 100%.
- Nenhuma credencial, token ou corpo de resposta HTTP é logado em caso de erro.
- URL fora da lista/domínio permitido é rejeitada sem efetuar request.
