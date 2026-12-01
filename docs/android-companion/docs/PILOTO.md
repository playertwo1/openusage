# Roteiro do piloto · Windows e Galaxy
Este guia só pode ser executado depois de implementar M2. Não é um manual para uma funcionalidade já existente.

1. Em ambiente autorizado, abra OpenUsage Windows e compare na UI os limites e a atualização por conta. Não fotografe contas com e-mail visível.
2. Ative o compartilhamento de teste e selecione quais contas quer ver no celular. Confirme o listener local e valide a rota com fixture antes de testar quaisquer valores reais.
3. Configure Tailscale Serve em HTTPS apenas na tailnet, com regras que limitem o acesso ao Galaxy autorizado. Valide em uma rede de teste. Não habilite Funnel. Verifique privilégio efetivo de um dispositivo autorizado, um não autorizado e um fora da tailnet. Se já houver outras rotas Serve no PC, não altere sua configuração global de forma indiscriminada.
4. No Android, instale o APK de teste por um método autorizado. Mantenha o app Tailscale ativo, informe a URL HTTPS da rede de teste e digite o código descartável que o OpenUsage Windows mostrar.
5. Compare no telefone 1 Codex, 2 Claude e 3 Antigravity ou um conjunto fictício equivalente; abra cada ID e confira uso e horários. Conceda ou negue notificações e teste as duas opções. Fixe até três cotas no widget.
6. Teste com Wi-Fi e dados móveis. Desative Tailscale e suspenda o PC em rodadas separadas: o dispositivo deve conservar o cache marcado, sem avisos falsos. Confirme a retomada e que toque em alerta/widget chega à conta correta.
7. Ao encerrar, desligue o compartilhamento no PC, revogue o telefone de teste, limpe os dados locais e retire somente o encaminhamento criado para este piloto. Confirme que o OpenUsage Windows continua coletando localmente.

Registre versão/commit, aparelho e launcher, hora da última leitura, resultado de cada cenário e qualquer passo não executado.
