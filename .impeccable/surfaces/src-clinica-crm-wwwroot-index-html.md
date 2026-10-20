---
version: 1
slug: "src-clinica-crm-wwwroot-index-html"
primary_target: "src/Clinica.Crm/wwwroot/index.html"
related_targets: []
---

# Central de relacionamento SemDor — redesenho (out/2026)

Escopo: a casca do CRM (barra lateral, barra superior, sino), Conversas, Meu dia e Agenda; as
demais telas herdam os tokens. Modo: Operate. Usuária: a secretária da recepção, com o paciente no
telefone, num notebook de 1366 px e às vezes no celular.

## Direction contract

THESIS: o padrão de CRM executado com acabamento de produto grande. A conversa tem a qualidade do
WhatsApp Web e a voz da SemDor. Recusa a pilha de camadas "papel de balcão" bege, as pílulas em
toda parte e o cabeçalho com dez botões do mesmo peso.

OWN-WORLD: fundo cinza-azulado frio e claro; folhas brancas com fio de 1 px; barra lateral azul-marinho
profundo, com o azul SemDor #284b9e como único acento de marca. O verde, o âmbar e o vermelho servem
só para estado. Conversa sobre papel de parede azul-acinzentado com padrão sutil. Balão de saída azul
claro SemDor, de entrada branco, ambos com cauda, hora e tiques dentro do balão. Fonte do sistema
(Segoe UI Variable / system-ui) e números tabulares em horários e contadores.

STORY: ela abre, vê quem precisa de resposta, clica na conversa, lê como no celular dela, responde e
segue. O sino mostra só o que é novo; o que ela já tratou sai do destaque.

FIRST VIEWPORT: barra lateral marinho de 236 px, com o logo e os grupos Atendimento e Gestão. Barra
superior branca de 60 px com o título, a busca, o sino com o número de não vistos, a
disponibilidade e a conta. Lista de 360 px com busca em pílula, abas segmentadas e linhas de
avatar 44, nome, hora, prévia e selo de não lidas. Conversa ao centro: cabeçalho branco com o
paciente e as ações (uma primária), faixa da ficha do paciente, mensagens sobre o papel de parede e
a barra de digitação em pílula com botão de envio redondo. Ficha à direita (320 px) com o cartão da
próxima consulta. A ação primária é Enviar.

FORM: o padrão de CRM (canon), escolhido pela usuária sobre o sorteio. seed:116e1be5e0f413eb

Interação-assinatura: a mensagem nova entra deslizando do seu lado, e os tiques passam de relógio
para ✓ e para ✓✓ azul. O sino balança quando chega um aviso novo e abre um painel com abas
(Pedem ação / Confirmaram), com "Marcar todas como lidas". Gramática de movimento: 160 a 260 ms,
ease-out exponencial, só transform, opacity e clip; `prefers-reduced-motion` desliga tudo.

FINISH: unreviewed and undocumented is unfinished; this build ends with the finish review, the verdict, DESIGN.md, and every shipping raster carrying its provenance
