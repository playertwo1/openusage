# OpenUsage Android: kit de início
Companion do [fork Windows de Rafael](https://github.com/playertwo1/openusage), para consultar cotas do Galaxy sem abrir o PC e receber avisos locais. Funciona exclusivamente pelo Tailscale e não faz login em provedores. Este ZIP contém especificações, referências editáveis e dados fictícios de teste. Não é um APK nem altera o repositório, o Windows ou a tailnet.

**[Baixar o kit completo nos GitHub Releases](https://github.com/playertwo1/openusage/releases)**. Ele inclui também os PNGs em alta resolução.

## Comece aqui
1. Leia [AGENTS.md](AGENTS.md), [ROADMAP.md](ROADMAP.md) e [DESIGN.md](DESIGN.md).
2. Veja [as imagens atuais](mockups/README.md). Na tela inicial e no widget, a referência aprovada usa **pontinhos**.
3. Leia [arquitetura e segurança](docs/ARQUITETURA.md), [contrato](docs/API.md) e [testes](docs/TESTES.md).
4. Implemente apenas a fatia M0/M1 primeiro: a mesma fixture deve alimentar o Compose e passar no contrato do Windows. Ver [briefing do primeiro agente](docs/INICIO.md).

O Windows existente é C#/.NET 10 com WPF. O Android proposto é Kotlin/Jetpack Compose, com Glance para o widget e WorkManager para checagens locais. Não confundir este fork com o port Tauri de terceiros. Não criar um segundo coletor, um daemon novo ou uma sincronização pública.

Guia futuro de validação física: [PILOTO.md](docs/PILOTO.md).
