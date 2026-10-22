# Product

<!-- impeccable:product-schema 1 -->

## Platform

web

## Users

- **Principal: a secretária da recepção da Clínica SemDor**, com o paciente no telefone ou no
  balcão. Usa o CRM o dia inteiro, quase sempre num notebook de 1366 px, às vezes no celular
  (≤ 760 px). Ela olha de relance, entre uma ligação e outra.
- **Secundária: a gestão** (direção e gerente), nas telas de gestão (visão geral, operação,
  relatórios, auditoria, configurações).

## Product Purpose

A mesa de trabalho da recepção: num lugar só, a secretária conversa com o paciente pelo WhatsApp
e pelo SMS, consulta a agenda, marca, remarca e cancela horários (pela ponte do Clinica), acompanha
quem confirmou, quem não vem e quem não respondeu ao lembrete, e escreve a quem está em
tratamento e sumiu (Relacionamento). Sucesso: ela não precisa trocar de sistema para atender um
paciente.

## Positioning

Não é ferramenta de marketing: sem disparo em massa, campanha ou funil. A agenda e as regras são do
Clinica (lidas pela ponte, nunca copiadas). "Coisas simples, mas funcionais."

## Operating Context

- Caixa de entrada única WhatsApp (Meta Cloud API) + SMS (Brevo), com notas internas, modelos
  aprovados da Meta e janela de 24 h do WhatsApp.
- Sino de avisos da agenda: confirmou, não vem, sem resposta. O rascunho da mensagem entra no campo
  de resposta para a secretária revisar e enviar; o CRM nunca envia sozinho.
- Ficha do paciente da conversa: o telefone não é identidade, a recepção confere.
- Chat da equipe da clínica (out/2026, `CRM_TEAM_CHAT_ENABLED`): o mesmo chat dos apps num painel
  "Equipe" — canais, diretas, o Sistema SemDor (agenda e confirmações por regras, sem IA) e os pedidos
  de quem atende à recepção, que também entram no sino (`docs/chat-da-equipe-no-crm.md`).
- Produção na VPS 2, servida pelo próprio app ASP.NET (front estático em `src/Clinica.Crm/wwwroot`).

## Capabilities and Constraints

- Front em HTML/CSS/JS sem framework e sem build; CSP `style-src 'self'; script-src 'self'`:
  nada de fonte, script ou estilo externo, nem `style=""` inline.
- Textos e telas em pt-BR. SMS sem acento (GSM-7), até 3 partes.
- Regras de tela da recepção (CLAUDE.md): responsivo é requisito; uma porta por pergunta;
  função que saiu, sai inteira (IA, funil, tarefas, fila de ligações); o que pede ação vira aviso
  no sino; a ação é escrever, não ligar; relacionamento é de quem trata.
- Compilação e testes rodam no CI do GitHub, não no PC do usuário.

## Brand Commitments

- Logo SemDor (`wwwroot/assets/logo-semdor.png`, `simbolo-semdor.png`) e o azul da marca
  **#284b9e**. Tipografia, neutros, cores de apoio e estilo estão livres para o redesenho
  (decisão de out/2026).
- **Visual: o padrão de CRM, com acabamento de produto grande** (decisão da direção em 20/10/2026,
  depois de recusar mundos visuais temáticos: "o que mais se aproxima é o canon"). Sem metáfora
  temática. A conversa tem o acabamento do **WhatsApp Business/Web** (balões, fundo, tiques,
  barra de digitação), com o estilo próprio da SemDor.

## Evidence on Hand

- Capturas antigas em `docs/ui/`. Não há depoimentos, números públicos nem fotos da clínica; não inventar.

## Product Principles

1. A secretária com o paciente no telefone decide o desenho: o que ela vê de relance, quantos cliques dá.
2. O que pede ação aparece sozinho (sino, Meu dia, topo da agenda); ninguém precisa lembrar de abrir uma tela.
3. Uma verdade só: a regra mora no Clinica, a mesma palavra nas duas pontas.
4. Nada sai para o paciente sem revisão humana.
5. Toda mudança responde em UX · DX · CX.

## Accessibility & Inclusion

Uso prolongado o dia todo: contraste confortável, alvos de toque no celular, foco visível,
`prefers-reduced-motion` respeitado.
