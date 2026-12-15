# Roteiro de reimplementação do ViverApp

## Visão do produto

Reescrever o ecossistema atual como uma aplicação web segura, responsiva e operável, mantendo o legado apenas como fonte de requisitos. O destino é uma solution .NET 10 com Blazor, ASP.NET Core API, MySQL 8.0.41, processamento assíncrono durável, SignalR/WebRTC, PagBank e Cloudflare R2/CDN.

O roteiro evita um “big bang”: cada fase deve entregar um incremento verificável em branch própria, com build, testes, migrations aplicadas e critérios de saída satisfeitos.

## Decisões iniciais

1. **Arquitetura:** monólito modular. `ViverApp.Web` e `ViverApp.Api` são processos separados; regras de negócio serão agrupadas por módulos e não por camadas genéricas globais.
2. **Workers:** e-mail, SMS via SMSBarato e rotinas agendadas entram inicialmente na API como hosted services sobre uma fila/outbox persistida no MySQL. Firebase e push não fazem parte do novo produto. O módulo será extraível se volume, disponibilidade ou escalabilidade justificarem outro processo.
3. **Vídeo:** o hub de sinalização SignalR entra na API. A mídia WebRTC continua ponto a ponto quando adequado, com STUN/TURN e autorização de salas. Estado de presença não dependerá de dicionário estático em memória.
4. **Autenticação web:** padrão BFF/cookie seguro para o navegador. Credenciais e tokens sensíveis permanecem no servidor; não serão armazenados no storage do browser.
5. **Persistência:** Entity Framework Core DB-First para a nova aplicação, exclusivamente em MySQL 8.0.41. `viverappmobile` é uma referência estritamente somente leitura; `viverappweb` será o banco novo e a única fonte dos models EF e contratos web. O schema novo evoluirá por migrations SQL obrigatórias, executadas antes de cada novo scaffold.
6. **Armazenamento:** migrar anexos do mecanismo legado compatível com S3/B2 para Cloudflare R2, servidos por domínio próprio/CDN com URLs assinadas quando o conteúdo não for público.
7. **Segurança:** controles serão parte de cada fase, não uma revisão tardia. A Fase 3 estabelece a base transversal antes das funcionalidades sensíveis.

## Regras de passagem entre fases

Cada fase deve:

- começar em `codex/fase-NN-descricao` fora de `main`/`master`;
- executar apenas uma fase por branch e parar sem antecipar a seguinte;
- registrar critérios de aceite e decisões arquiteturais relevantes;
- consultar CodeGraph primeiro quando `.codegraph/` existir;
- compilar sem warnings e executar todos os testes afetados;
- criar, revisar e **aplicar todas** as migrations pendentes no MySQL 8.0.41;
- não incluir segredo nem mudança em qualquer projeto legado;
- atualizar este roteiro quando uma descoberta alterar dependências ou escopo.

## Fase 0 — Fundação da solution

**Objetivo:** criar a base vazia e as regras de trabalho.

**Escopo:**

- solution `ViverApp.slnx` em .NET 10;
- Blazor Web App com interatividade Server;
- ASP.NET Core Web API sem endpoints de negócio;
- SDK fixado, warnings como erros, ignores locais, documentação e `AGENTS.md`;
- `UserSecretsId` na API;
- transferência segura apenas de `LocalConnection` e da seção PagBank; exclusão das strings Azure.

**Saída:** restore e build bem-sucedidos; nenhum pacote ou feature de negócio; nenhum segredo no repositório.

## Fase 1 — Descoberta funcional, riscos e arquitetura executável

**Estado:** concluída e incorporada à `main` do repositório Web.

**Objetivo:** transformar o comportamento espalhado pelo MAUI/API/workers/hub em requisitos confiáveis antes de portar código.

**Entregas:**

- mapa de jornadas por perfil: paciente, médico, gestor e administrador;
- inventário de endpoints, tabelas, telas, regras, jobs, integrações e arquivos;
- matriz “legado → módulo/caso de uso novo”, marcando manter, corrigir ou remover;
- glossário do domínio e estados válidos de agendamento, pagamento e usuário premium;
- classificação LGPD dos dados, retenção, consentimento e bases legais a validar;
- threat model com fronteiras de confiança e riscos STRIDE/OWASP;
- ADRs para autenticação, módulos, fila/outbox, vídeo, armazenamento e implantação;
- estratégia de testes e ambientes;
- levantamento específico da experiência de login Google existente, inclusive configurações externas que não estejam visíveis no código atual.

**Saída:** backlog priorizado, diagramas e decisões aprovadas; nenhuma portabilidade cega de código legado.

**Artefatos:** [índice da Fase 1](fase-01/README.md) e [ADRs](adr/README.md).

## Fase 2 — Banco DB-First, modelo de domínio e baseline de dados

**Estado:** concluída em `codex/fase-02-banco-db-first`; integração à `main` autorizada pelo proprietário.

**Objetivo:** criar persistência segura sem perder nem corromper o banco local existente.

**Entregas:**

- inventário somente leitura e backup restaurável de referência do schema `viverappmobile`, sem qualquer alteração nesse banco;
- criação do banco novo `viverappweb` na conexão local, validando MySQL 8.0.41 e o nome do alvo antes de executar DDL;
- desenho da nova estrutura sem obrigação de reproduzir tabelas, nomes ou problemas do legado;
- módulos/entidades iniciais, convenções de nomes, UTC, precisão monetária e concorrência otimista;
- runner de migrations SQL versionadas, com histórico no próprio `viverappweb`;
- primeira migration/baseline SQL aplicada exclusivamente em `viverappweb`;
- scaffold DB-First reproduzível do `DbContext` e das entidades a partir de `viverappweb`, usando provedor compatível com MySQL 8.0.41 e versão explícita;
- models e contratos novos baseados exclusivamente no novo schema, sem reutilizar classes de `ViverApp.Shared`;
- seeds apenas para dados de referência, idempotentes e versionados;
- testes de integração contra MySQL 8.0.41 real, nunca SQLite como substituto;
- plano de reconciliação e migração de dados legados.

**Saída:** migrations SQL listadas e aplicadas em `viverappweb`, scaffold DB-First reproduzido, schema e scripts de rollback validados, `viverappmobile` comprovadamente inalterado e zero uso de Azure/SQL Server. Ensaio destrutivo de rollback não é exigido.

## Fase 3 — Fundação de segurança, privacidade e observabilidade

**Estado:** concluída e integrada à `main`.

**Objetivo:** estabelecer controles transversais antes de expor funcionalidades.

**Entregas:**

- HTTPS/HSTS, cookies `Secure`/`HttpOnly`/`SameSite`, antiforgery e CORS por allowlist;
- CSP com nonces/hashes, Permissions-Policy, proteção de framing, MIME sniffing e referrer policy;
- rate limiting por endpoint/identidade/IP, limites de payload e timeout/cancelamento;
- validação central, Problem Details, encoding contextual e proteção a XSS, SQL injection, SSRF, path traversal e mass assignment;
- honeypot em formulários públicos como sinal complementar, sem substituir rate limiting/CAPTCHA adaptativo;
- bloqueio progressivo, detecção de abuso e respostas sem enumeração de contas;
- auditoria imutável para ações críticas e logs estruturados com correlação e redação de PII/segredos;
- health/readiness checks sem revelar detalhes; métricas, tracing e alertas;
- varredura de dependências, SAST, secret scanning e baseline de testes OWASP;
- política de backup, retenção, restauração e resposta a incidentes.

**Saída:** checklist de segurança automatizado e threat model atualizado.

**Artefatos:** [índice da Fase 3](fase-03/README.md).

## Fase 4 — Identidade, login Google/e-mail/SMS e autorização

**Estado:** concluída e integrada à `main`.

**Objetivo:** substituir a autenticação legada por identidade moderna e políticas por perfil.

**Entregas:**

- ASP.NET Core Identity adaptado ao MySQL, sessões revogáveis e confirmação de contato;
- senhas com hash adaptativo, salgado e versionado (preferência inicial: Argon2id após validação da biblioteca; fallback documentado para o hasher robusto do Identity);
- remoção completa de criptografia reversível para novas credenciais;
- transição auditada sem transportar AES/ECB: contas legadas futuramente elegíveis entram sem a credencial reversível e executam redefinição forçada por contato confirmado; a chave AES não entra no runtime Web;
- login local por e-mail ou telefone, com senha armazenada somente como hash, além do login Google;
- confirmação e recuperação por código curto, de uso único e armazenado como hash, enviado por e-mail ou SMSBarato; nunca enviar senha temporária em texto claro;
- Google OpenID Connect/OAuth 2.0 com `state`, `nonce`, PKCE quando aplicável, e-mail verificado e vínculo explícito de conta para impedir account takeover;
- exatamente um papel por conta entre Paciente, Médico, Gestor e Administrador, com policies e checagem de ownership na API;
- acesso por Google, e-mail/telefone com senha ou código de verificação, com MFA obrigatório para administrador por TOTP ou recovery code de uso único; chaves de acesso/WebAuthn foram desativadas na fase 22;
- gestão de dispositivos/sessões, rotação, revogação e eventos de segurança;
- testes para brute force, enumeração, CSRF, fixation, redirect indevido, privilege escalation e vínculo Google.

**Saída:** matriz de autorização coberta por testes e nenhuma senha reversível restante no novo sistema.

## Fase 5 — Cadastros e configuração clínica

**Estado:** concluída e integrada à `main`.

**Objetivo:** reconstruir os dados mestres usados pelas jornadas.

**Entregas:**

- concluir a configuração externa do cliente OAuth Web do Google e validar o handshake real sem versionar credenciais;
- usuários e perfis profissionais;
- clínica, especialidades, tipos de atendimento e feriados;
- disponibilidade da clínica e de médicos;
- aprovação/status de profissionais e regras administrativas;
- APIs versionadas, paginação, filtros, validação e auditoria;
- primeiras telas responsivas de manutenção conforme o design system da Fase 6.

**Saída:** CRUDs autorizados por política, sem exposição direta de entidades EF.

**Artefatos:** [índice da Fase 5](fase-05/README.md) e [matriz de acesso da API](fase-05/API-E-AUTORIZACAO.md).

## Fase 6 — Design system e shell web responsivo

**Estado:** concluída e integrada à `main`.

**Objetivo:** redesenhar a experiência MAUI para web, preservando a identidade útil sem copiar limitações mobile.

**Entregas:**

- inventário visual do XAML, marca, cores, tipografia e iconografia;
- tokens, componentes reutilizáveis e documentação de estados;
- navegação adaptativa: celular, tablet, notebook, desktop largo e zoom de 200%;
- shells específicos por perfil com menus e densidade adequados, sem confiar na UI para autorização;
- layouts para tabelas/filtros no desktop e cartões/ações no mobile;
- loading, skeleton, vazio, erro, offline/degradação e sessão expirada;
- WCAG 2.2 AA, teclado, leitor de tela, foco, contraste e redução de movimento;
- testes visuais e de acessibilidade nos breakpoints acordados.

**Saída:** biblioteca visual aprovada e páginas-base prontas para receber os fluxos.

**Artefatos:** [índice da Fase 6](fase-06/README.md), [design system](fase-06/DESIGN-SYSTEM.md) e [acessibilidade e responsividade](fase-06/ACESSIBILIDADE-E-RESPONSIVIDADE.md).

## Fase 7 — Agenda e agendamento do paciente

**Estado:** concluída e integrada à `main` em `54f43b1`.

**Objetivo:** entregar a jornada principal de descoberta e marcação.

**Entregas:**

- busca/filtro de profissionais, especialidades, modalidade e disponibilidade;
- criação de agendamento com transação, idempotência e proteção contra dupla reserva;
- timezone explícito, conflitos de agenda, feriados, limites e validações de negócio;
- reagendamento e cancelamento conforme políticas;
- agenda futura e detalhes para paciente;
- testes de concorrência e estados extremos.

**Saída:** jornada responsiva ligada à API, com horários calculados no servidor e alterações protegidas contra repetição e disputa concorrente.

**Artefatos:** [índice da Fase 7](fase-07/README.md), [API e regras](fase-07/API-E-REGRAS.md) e [concorrência e idempotência](fase-07/CONCORRENCIA-E-IDEMPOTENCIA.md).

## Fase 8 — Jornadas de médico e gestor

**Estado:** concluída e integrada à `main` no commit `09382d3`.

**Objetivo:** entregar operação clínica e gestão de pacientes.

**Entregas:**

- agenda, histórico, filtros e detalhes;
- gestão de disponibilidade e modalidades;
- lista autorizada de pacientes vinculados;
- conclusão de consulta, relatório médico e regras de visibilidade;
- controles de acesso por papel, ownership e vínculo profissional/paciente, sem tenancy ou multiclínica, e trilha de auditoria;
- adaptação de fluxos densos para desktop/tablet sem prejudicar mobile.

**Saída:** médico e gestor só acessam dados permitidos e toda alteração crítica é auditada.

**Artefatos:** [índice da Fase 8](fase-08/README.md), [API e autorização](fase-08/API-E-AUTORIZACAO.md) e [sigilo e ciclo clínico](fase-08/SIGILO-E-CICLO-CLINICO.md).

## Fase 9 — PagBank Checkout em produção

**Estado:** concluída e integrada à `main` no commit `701dae4`. A ativação externa permanece deliberadamente pendente de ambiente público e autorização explícita.

**Objetivo:** reimplementar cobrança sem confiar no navegador nem no comportamento frágil legado.

**Entregas:**

- validação da versão atual da API e documentação oficial do PagBank no início da fase;
- cliente HTTP resiliente com configuração tipada e token de produção somente no backend;
- criação de checkout a partir de valores calculados no servidor;
- idempotência ponta a ponta para criação, retorno e webhook;
- validação de autenticidade/assinatura do webhook segundo a especificação oficial vigente;
- máquina de estados de pagamento, proteção contra replay, processamento transacional e reconciliação periódica;
- páginas de retorno/sucesso/erro que consultam o estado real no servidor;
- política de reembolso/cancelamento e trilha financeira auditável;
- testes sandbox, testes de contrato e roteiro controlado para produção sem cobrança acidental.

**Saída:** cenários duplicados, atrasados, forjados e fora de ordem cobertos; ativação de produção exige autorização explícita.

**Artefatos:** [índice da Fase 9](fase-09/README.md), [integração e estados](fase-09/INTEGRACAO-E-ESTADOS.md), [segurança e idempotência](fase-09/SEGURANCA-E-IDEMPOTENCIA.md) e [runbook de produção](fase-09/RUNBOOK-PRODUCAO.md).

## Fase 10 — Acesso e fundação compartilhada

**Estado:** concluída e integrada à `main`.

**Plano detalhado:** [Acesso e fundação compartilhada](FASE-10-ACESSO-E-FUNDACAO-COMPARTILHADA.md).

## Fase 11 — Experiência completa do Paciente

**Estado:** concluída e integrada à `main` no commit de merge `2d48185`; homologações externas permanecem pendentes. Evidências e limitações em [Implementação e validação](FASE-11-IMPLEMENTACAO-E-VALIDACAO.md).

**Plano detalhado:** [Experiência completa do Paciente](FASE-11-EXPERIENCIA-PACIENTE.md).

## Fase 12 — Experiência completa do Médico

**Estado:** concluída e integrada à `main` no commit de merge `b1e7fdf`; homologações externas permanecem registradas localmente. Evidências e limitações em [Implementação e validação](FASE-12-IMPLEMENTACAO-E-VALIDACAO.md).

**Plano detalhado:** [Experiência completa do Médico](FASE-12-EXPERIENCIA-MEDICO.md).

## Fase 13 — Experiência completa do Gestor

**Estado:** concluída e integrada à `main` no commit de merge `d6469d9`; homologações externas permanecem registradas localmente. Evidências e limitações em [Implementação e validação](FASE-13-IMPLEMENTACAO-E-VALIDACAO.md).

**Plano detalhado:** [Experiência completa do Gestor](FASE-13-EXPERIENCIA-GESTOR.md).

## Fase 14 — Experiência completa do Administrador e fechamento da paridade

**Estado:** implementação concluída, validada e integrada à `main` em 8 de setembro de 2026. Evidências em [Implementação e validação](FASE-14-IMPLEMENTACAO-E-VALIDACAO.md) e [Matriz final de paridade](FASE-14-MATRIZ-PARIDADE.md).

**Plano detalhado:** [Experiência completa do Administrador](FASE-14-EXPERIENCIA-ADMINISTRADOR.md).

## Fase 15 — Anexos, Cloudflare R2, domínio e CDN

**Objetivo:** substituir o armazenamento transitório usado pela paridade funcional por Cloudflare R2, migrar documentos/mídia legados e entregar objetos com segurança e eficiência.

**Estado:** implementação concluída e validada em 8 de setembro de 2026 na branch `codex/fase-15-cloudflare-r2-dominio-cdn`. Decisões, inventário, evidências e runbook em [Implementação e operação do armazenamento](FASE-15-IMPLEMENTACAO-E-OPERACAO.md).

**Entregas:**

- inventário e checksum dos objetos no storage legado;
- buckets/ambientes separados no Cloudflare R2, menor privilégio e rotação de credenciais;
- uploads validados por tamanho, extensão, MIME real e antivírus/quarentena;
- chaves de objeto não previsíveis, metadados mínimos, criptografia e política de retenção;
- URLs assinadas e curtas para conteúdo privado; nada médico deve se tornar público por CDN;
- domínio próprio, DNS, TLS, regras de cache, invalidação e proteção de hotlink quando aplicável;
- migração em lotes com retry, relatório de divergências, dual-read temporário e rollback;
- testes de autorização, cache e indisponibilidade.

**Saída:** 100% dos objetos reconciliados e acesso privado comprovado antes de desligar o storage antigo.

## Fase 16 — Pacientes, atendimento e chegada

**Estado:** concluída, validada pelo proprietário e integrada à `main` no merge `f59755c` em 10 de setembro de 2026.

**Plano detalhado:** [Pacientes, atendimento e chegada](FASE-16-PACIENTES-ATENDIMENTO-E-CHEGADA.md).

## Fase 17 — Caixa e reversões financeiras

**Estado:** concluída e integrada à `main` no merge `031b9d2` em 14 de setembro de 2026. Migrations DB-First aplicadas no MySQL local, build e validações automatizadas concluídas; homologações manuais e externas remanescentes estão registradas localmente.

**Plano detalhado:** [Caixa e reversões financeiras](FASE-17-CAIXA-E-REVERSOES-FINANCEIRAS.md).

## Fase 18 — Prontuário eletrônico

**Estado:** implementada em 14 de setembro de 2026 na branch `codex/fase-18-prontuario-eletronico`; migration DB-First aplicada no MySQL local, suíte automatizada aprovada e homologações manuais registradas localmente.

**Plano detalhado:** [Prontuário eletrônico](FASE-18-PRONTUARIO-ELETRONICO.md).

## Fase 19 — Agenda visual, Psicólogo e atendimentos sem cobrança

**Estado:** implementada e integrada à `main`; validação visual física no monitor 3 permanece pendente.

**Plano detalhado:** [Agenda visual, Psicólogo e atendimentos sem cobrança](FASE-19-AGENDA-PSICOLOGO-E-ATENDIMENTOS-SEM-COBRANCA.md).

**Matriz de acesso:** [autorização e contratos da Fase 19](fase-19/AUTORIZACAO-E-CONTRATOS.md).

## Fase 20 — SEO, privacidade, cookies e conformidade Web

**Estado:** integrada à `main` antes do início da Fase 21. Os controles técnicos e documentos aprovados estão implementados; a indexação pública segue desabilitada até a homologação do domínio e das dependências externas registradas em `.local/PENDENCIAS.md`.

**Plano detalhado:** [SEO, privacidade, cookies e conformidade Web](FASE-20-SEO-PRIVACIDADE-E-CONFORMIDADE-WEB.md).

**Inventário e bloqueios:** [publicação, cookies e dependências jurídicas](fase-20/PUBLICACAO-E-INVENTARIO.md).

## Fase 21 — Layout Web com navegação lateral e disponibilidade profissional variável

**Estado:** integrada à `main` em `f651c3d`. Migration 0039 aplicada e verificada no MySQL local; validação automatizada e visual descritas no plano detalhado. As homologações restantes estão no registro local de pendências.

**Plano detalhado:** [Layout Web e disponibilidade profissional](FASE-21-LAYOUT-WEB-E-DISPONIBILIDADE-PROFISSIONAL.md).

## Fase 22 — E-mail, SMS e jobs dentro da API

**Estado:** integrada à `main` em merge da branch `codex/fase-22-email-sms-jobs-api`. Migrations 0040–0045 aplicadas e verificadas no MySQL local. A entrega externa de notificações de negócio e o scheduler permanecem desligados por padrão até homologação autorizada; o processamento interno é local. Passkeys foram removidas. As procedures de corte alfa e atendimento vencido estão preparadas em `database/procedures`, fora das migrations e sem instalação/execução.

**Operação e ativação:** [runbook da Fase 22](fase-22/OPERACAO.md).

**Objetivo:** ampliar os envios já visíveis na experiência Web e substituir definitivamente os workers separados por processamento durável e observável.

**Entregas:**

- transactional outbox no MySQL para e-mail, SMS e eventos internos;
- hosted services modulares com claim atômico, idempotência, backoff com jitter, dead-letter e reprocessamento administrativo;
- coordenação segura para múltiplas instâncias da API, sem duplicidade por memória local;
- templates versionados e seguros, preferências/consentimento e supressão;
- provedores de e-mail e SMSBarato encapsulados e substituíveis;
- scheduler persistido para lembretes e manutenção;
- métricas de fila, latência, falha e alertas; payloads sensíveis redigidos;
- testes de crash entre envio e confirmação, concorrência e indisponibilidade do provedor.

**Saída:** workers legados deixam de ser necessários somente após execução paralela controlada e reconciliação.

## Fase 23 — Videochamada segura

**Objetivo:** levar as jornadas WebRTC funcionais das Fases 11 e 12 a uma sinalização distribuída, resiliente e pronta para produção.

**Plano de implementação e aceite:** [Videochamada segura](fase-23/PLANO.md). A implementação ocorre somente na branch `codex/fase-23-videochamada-segura`.

**Entregas:**

- o Médico ou Psicólogo hospedeiro pode abrir a reunião de um atendimento online elegível, copiar um link temporário e enviá-lo a uma pessoa **sem conta**, que entra pelo navegador sem cadastro; o link não revela dados clínicos nem concede acesso ao restante do sistema;
- controles independentes para cada participante ligar/desligar o próprio microfone e câmera, além de escolher entre os dispositivos de entrada de áudio e vídeo disponíveis, inclusive durante a chamada;
- até **quatro participantes simultâneos por link/sala**, contando o Médico ou Psicólogo hospedeiro, com recusa clara da quinta conexão e reconexão segura;
- SignalR autenticado dentro da API e autorização por agendamento/sala;
- identificadores imprevisíveis e credenciais de sala temporárias;
- mensagens de sinalização com schema/limites, rate limiting e rejeição de payloads inválidos;
- presença distribuída com expiração, sem `static Dictionary` como fonte de verdade;
- STUN/TURN com credenciais efêmeras, HTTPS/WSS e allowlist de origem;
- consentimento/permissões de câmera e microfone, estados de reconexão e teste de rede;
- nenhuma gravação por padrão; qualquer gravação futura exige fase própria de privacidade;
- testes com dois participantes, queda/reentrada, múltiplas instâncias e tentativa de acesso indevido.

**Saída:** somente participantes autorizados sinalizam na sala e a solução escala além de uma instância.

## Fase 24 — Administração, analytics e operação

**Objetivo:** endurecer o backoffice e os analytics funcionais da Fase 14 com controles elevados e recursos de operação de produção.

**Implementação e validação:** [Administração, analytics e operação](fase-24/IMPLEMENTACAO.md). Implementação exclusiva da branch `codex/fase-24-administracao-analytics-operacao`.

**Entregas:**

- gestão de usuários, da clínica única, agendamentos, premium e notificações;
- MFA obrigatório, step-up authentication para ações críticas e sessões administrativas curtas;
- segregação de funções e dupla confirmação para ações de alto impacto;
- dashboards calculados no servidor com consultas limitadas e dados minimizados;
- exportações assíncronas, auditadas, expiradas e protegidas;
- console de filas/reprocessamento sem revelar segredos ou payloads médicos.

**Saída:** trilha auditável e testes de elevação horizontal/vertical de privilégio.

## Fase 25 — Robustez, desempenho e segurança ofensiva

**Estado:** concluída para o marco atual por decisão do proprietário em 28/09/2026. As verificações externas e de carga ainda não realizadas permanecem explicitamente registradas em `.local/PENDENCIAS.md`; esta decisão não equivale à aprovação desses portões para produção.

**Execução e evidências:** [implementação e validação](fase-25/IMPLEMENTACAO-E-VALIDACAO.md) e [operação](fase-25/OPERACAO.md).

**Objetivo:** preparar o conjunto funcional para tráfego e ataques reais.

**Entregas:**

- testes de carga para login, agenda, checkout, SignalR e workers;
- otimização de queries/índices medida por evidência;
- testes de caos de provedores e retomada de jobs;
- DAST convencional, revisão OWASP ASVS, revisão humana/independente e correção dos achados antes do pentest abrangente da Fase 27;
- SBOM, dependências fixadas, assinatura/proveniência dos artefatos e pipeline de atualização;
- revisão LGPD, acessibilidade e compatibilidade de navegadores;
- SLOs, alertas acionáveis e runbooks.

**Saída:** nenhum achado crítico/alto aberto e metas de desempenho/SLO atendidas.

## Fase 26 — Infraestrutura, Cloudflare e CI/CD

**Estado:** pausada a pedido do proprietário em 30/09/2026, com o trabalho local integrado à `main`. O destino será uma máquina física Windows Server com MySQL 8.0.41 local; ainda não está preparada. O pacote, os portões e o runbook estão em [Windows Server, IIS e Cloudflare](fase-26/WINDOWS-SERVER-IIS.md). Publicação, CI remoto, Cloudflare da aplicação e homologações visuais autenticadas permanecem em `.local/PENDENCIAS.md`; esta integração não equivale a deploy nem a saída concluída da fase.

**Objetivo:** publicar sem Azure, com entrega repetível e origem protegida.

**Entregas:**

- ambientes separados, infraestrutura documentada e configuração por segredo;
- domínio próprio no Cloudflare, DNSSEC, TLS estrito, CDN, WAF, bot management/rate rules conforme plano contratado;
- origem acessível apenas pelos caminhos necessários e headers/IPs confiáveis validados corretamente;
- deploy imutável com health checks, rollback e migrations coordenadas;
- banco MySQL 8.0.41 com backup criptografado, restore testado e plano de recuperação;
- CI com restore/build/test/format, migration script revisado, SAST/SCA/secret scan e artefatos versionados;
- monitoramento de certificado, domínio, disponibilidade, filas e pagamentos.

**Saída:** ensaio de deploy/rollback/restore aprovado. Compra e alterações externas exigem autorização do usuário.

## Fase 27 — Pentest abrangente conduzido pelo Codex

**Estado:** duas rodadas locais parciais autorizadas em 01–02/10/2026 na branch `codex/fase-27-pentest-abrangente`. Os três defeitos reproduzidos receberam a [correção de produção vS1](FASE-27-CORRECOES-PRODUCAO-VS1.md) em branch própria; a cobertura ofensiva ainda é parcial e não há aprovação de segurança para produção. A Fase 26 permanece pausada e a origem de produção não existe.

**Planos:** [pentest abrangente](FASE-27-PENTEST-ABRANGENTE.md) e [segunda campanha aprofundada](FASE-27-SEGUNDA-CAMPANHA-AGRESSIVA.md). **Evidências:** [primeira rodada](FASE-27-RELATORIO-PENTEST.md), [segunda rodada](FASE-27-RELATORIO-PENTEST-RODADA-2.md) e [matriz de cobertura](FASE-27-MATRIZ-COBERTURA.md). Não há aprovação de segurança para produção nesta etapa.

## Fase 28 — Migração final e lançamento gradual

**Objetivo:** migrar dados e usuários com risco controlado.

**Entregas:**

- ensaio completo com cópia anonimizada/sintética e medição de duração;
- validações por contagem, checksum e invariantes de negócio;
- conversão final de senhas para hash ou fluxo de redefinição seguro;
- migração/reconciliação de arquivos, agendamentos, pagamentos e filas;
- janela de corte, modo manutenção quando necessário e plano de rollback;
- canário/feature flags, monitoramento intensivo e suporte;
- comunicação e procedimentos de incidentes.

**Saída:** reconciliação assinada, métricas saudáveis e rollback ainda possível.

## Fase 29 — Desativação controlada do legado

**Objetivo:** encerrar componentes antigos somente depois da estabilidade comprovada.

**Entregas:**

- período de estabilidade e critérios objetivos cumpridos;
- revogação/rotação de credenciais antigas e remoção de acessos externos;
- retenção legal de dados/logs, backup final e documentação operacional;
- desligamento do worker, API, VideoHub e storage antigos sem editar seu código-fonte;
- pós-implementação, custos e backlog de melhorias.

**Saída:** ausência de tráfego/dependências legadas confirmada e plano de recuperação arquivado.

## Fase 30 — Laudo oftalmológico e atendimentos no prontuário

**Estado:** implementação antecipada a pedido do proprietário na branch `codex/fase-30-prontuario-oftalmologico`, sem executar as fases 28 e 29. Escopo, migrações e validações estão em [Fase 30 — Prontuário oftalmológico](FASE-30-PRONTUARIO-OFTALMOLOGICO.md). A inspeção visual autenticada continua pendente; não há merge ou publicação implícitos.

**Objetivo:** substituir o resumo único por campos oftalmológicos estruturados quando o profissional possuir Oftalmologia e consultar cada atendimento elegível diretamente no prontuário do paciente, com PDF individual.

## Fase 31 — Operação, chat e agenda diária

**Estado:** em implementação na branch `codex/fase-31-operacao-chat-agenda`, sob solicitação direta do proprietário. Escopo, migration, testes e limitação visual constam em [Fase 31 — Operação, chat e agenda diária](FASE-31-OPERACAO-CHAT-AGENDA.md). Não há merge ou publicação implícitos.

## Fase 32 — Pagamento posterior e impressões operacionais

**Estado:** implementada e validada localmente na branch `codex/fase-32-pagamento-posterior-impressoes`. Commit, integração na main e push autorizados expressamente pelo proprietário em 15/10/2026. Regras, migrations, evidências e limitações externas em [Fase 32 — Pagamento posterior e impressões](FASE-32-PAGAMENTO-POSTERIOR-IMPRESSOES.md); pendências reais mantidas no registro local. A autorização de Git não ativa produção nem antecipa outra fase.

## Fase 33 — Agendamentos com tipos combinados

**Estado:** implementada e validada na branch `codex/fase-33-agendamentos-tipos-combinados`, após atualização da main. Commit e integração na main autorizados expressamente pelo proprietário, incluindo os complementos de CPF opcional, compatibilidade com Visual Studio e layout do seletor. Plano, evidências e limites em [Fase 33 — Tipos combinados](FASE-33-TIPOS-COMBINADOS.md). Permite combinar as quatro categorias, preservando especialidade, profissional, modalidade e regras financeiras. A integração exige PR e check `portable` aprovado; não ativa produção nem antecipa outra fase.

## Fase 34 — Aniversariantes e falta com pagamento pendente

**Estado:** implementada e validada localmente na branch `codex/fase-34-aniversariantes-falta-pagamento`, criada da main sincronizada com o GitHub. Commit e integração na main local autorizados pelo proprietário após as validações. Tela mensal de aniversariantes, aviso diário por usuário e configuração administrativa desativada por padrão para marcar falta em atendimentos Aguardando Pagamento. Migration 0064 aplicada no MySQL local e EF regenerado por DB-First. Evidências e limites em [Fase 34 — Aniversariantes e falta pendente](FASE-34-ANIVERSARIANTES-E-FALTA-PENDENTE.md). Push, ativação de produção e avanço de fase permanecem separados.

## Fase 35 — Cadastro e edição de usuários pelo Administrador

**Estado:** implementada e validada na branch `codex/fase-35-cadastro-edicao-usuarios-admin`, criada da main atualizada. Commit, merge na main e envio ao GitHub autorizados pelo proprietário após as validações, seguindo PR e check `portable`. Cadastro ativo e sem senha dos cinco perfis, e-mail de boas-vindas configurável e edição dos dados de qualquer cadastro, preservando papéis e segurança. Plano e evidências em [Fase 35 — Cadastro e edição administrativa](FASE-35-CADASTRO-EDICAO-USUARIOS-ADMIN.md). Migrations 0065/0066 aplicadas no MySQL local pelo fluxo DB-First. Inspeção visual integrada e entrega SMTP externa registradas nas pendências locais; ativação de produção e avanço de fase permanecem separados.

## Fase 36 — Agenda, catálogo e acréscimos

**Branch** · **codex/fase-36-agenda-catalogo-acrescimos**

- Gestor e Admin podem adicionar, editar e remover múltiplas faixas semanais recorrentes para o mesmo profissional.
- O catálogo da clínica exibe e filtra por especialidade. A gestão de usuários do Admin filtra por tipo de conta.
- Acréscimos pontuais para atendimentos com cobrança aceitam reais ou percentual. O teto administrativo inicial é de 30%. Desconto pontual e acréscimo são ambos calculados sobre o valor após o desconto Premium, quando houver, e aplicados separadamente ao total. A cobrança registrada bloqueia alteração de preço.
- O título cadastrado do profissional compõe o nome exibido nas telas, preservando o nome cadastrado para edição.
- A configuração de duração de serviço único começa desativada. Quando ativada, o agendamento feito pela equipe aceita de 2 a 720 minutos e valida esse período na disponibilidade. A duração registrada continua válida para reagendamento.
- A migration 0067 foi aplicada ao MySQL 8.0.41 local e os modelos EF foram regenerados a partir do banco.

**Validação:** build Release sem avisos; testes de agendamento, Web e persistência aprovados. O navegador integrado confirmou faixas consecutivas nos dois perfis, filtro de catálogo no Gestor, filtro de usuários no Admin e acréscimo no atendimento. Os dados sintéticos foram removidos. O teste do gatilho clínico depende do DEFINER ausente no MySQL local, já registrado nas pendências.

## Fase 37 — Procedimentos adicionais e configuração administrativa

**Branch** · `codex/fase-37-procedimentos-e-configuracoes`

- O agendamento exibe especialidades com profissional clínico ativo vinculado. O cadastro administrativo só salva especialidades secundárias selecionadas expressamente.
- Admin e Gestor podem acrescentar serviços ativos da especialidade em atendimentos abertos, preservando o horário. A configuração do Gestor vem habilitada.
- No atendimento em aberto financeiramente, os itens são somados ao valor a receber. No atendimento já quitado, a diferença é registrada com uma ou mais formas de pagamento no caixa do dia. Os recebimentos aparecem pelo mesmo número de atendimento. O cancelamento do pagamento reverte os recebimentos vinculados e preserva as entradas originais.
- A migration 0068 foi aplicada ao MySQL 8.0.41 local e o modelo EF foi regenerado. Rótulos administrativos foram reparados, valores foram preservados e a interface busca por nome ou chave e exibe checkboxes nos campos booleanos.
- As listas paginadas exibem a página atual e o total de páginas.
- **Ajustes na mesma fase.** O modal Editar procedimentos ordena os itens marcados primeiro. Os incluídos pelo modal podem ser removidos quando o atendimento aguarda pagamento ou quando for de Convênio ainda aberto. Em desktop, o pagamento complementar fica ao lado da lista. A migration 0069 preserva a origem dos itens e guarda os nomes por recebimento. No caixa e na impressão, esses nomes aparecem em Observação e a especialidade aparece na descrição de pagamentos e estornos.

**Validação:** a inclusão antes e depois do pagamento, o caixa filtrado pelo atendimento e o estorno dos recebimentos complementares foram testados no MySQL local. No navegador integrado foram conferidos o modal de Gestor e Admin, a inclusão de serviço pendente, a lista de especialidades, a troca da especialidade principal, a paginação e as configurações em desktop, tablet e celular. A validação do gatilho do prontuário preserva a pendência local do DEFINER.

## Fase 38 — Desconto e acréscimo de procedimentos complementares

**Branch** · `codex/fase-38-ajustes-pagamento-complementar`

- No Gestor e Administrador, o modal de edição de procedimentos calcula desconto em reais ou porcentagem e acréscimo sobre o subtotal dos novos serviços cobrados, após o Premium. Permanecem válidos os limites administrativos e a permissão de desconto do Gestor.
- O preço e os ajustes dos serviços já registrados são preservados. Cada complemento possui valores próprios e pode ser pago com múltiplas formas de pagamento; o caixa recebe os valores efetivamente cobrados.
- Serviços e financeiro detalha os complementos por recebimento, com subtotal, desconto, acréscimo e total. A migration 0071 guarda um registro financeiro por cobrança e distribui os ajustes pelos itens em centavos, permitindo conservar os valores após estorno e edição.

**Validação:** migration 0071 aplicada no MySQL 8.0.41 local, EF regenerado por DB-First, compilação sem avisos ou erros, 18 testes de caixa e 115 de Web aprovados. O navegador integrado confirmou o detalhamento financeiro e o recálculo em percentual e em reais no Gestor, com conferência desktop, tablet e celular. Os dados sintéticos foram removidos. O modal é compartilhado com o Admin; a inspeção autenticada desse perfil ainda depende do novo vínculo MFA local.

## Fase 39 — Exceções da disponibilidade semanal

Gestores com permissão de horários e administradores podem selecionar vários dias, inclusive de meses diferentes, para bloquear a grade recorrente do profissional. São elegíveis somente dias a partir de hoje que pertencem à grade ativa, sem feriado, sem bloqueio de dia inteiro e sem atendimentos em situação diferente de cancelado ou concluído. A API revalida o lote inteiro e registra cada bloqueio em auditoria. Bloqueios cadastrados podem ser editados ou removidos individualmente.

A migration 0072 identifica os bloqueios da grade recorrente. As faixas variáveis e as exceções existentes do perfil profissional conservam seu comportamento.

O fluxo de configuração do autenticador exibe um QR Code gerado pelo ViverApp e permite copiar a chave manual. Ele é compartilhado pela primeira entrada do Administrador e pela ativação após entrar em Segurança da conta.

No navegador integrado, foram conferidos a seleção de datas entre meses, o bloqueio em lote, os rótulos de modalidade em português e a exibição e cópia da chave do autenticador em desktop, tablet e celular. Os testes com MySQL 8.0.41 verificaram a rejeição de feriados, o efeito dos estados dos atendimentos, a edição de bloqueios e o isolamento do modo variável.

## Marcos sugeridos

- **Marco A — Base confiável:** Fases 0 a 4.
- **Marco B — MVP clínico web:** Fases 5 a 8.
- **Marco C — Paridade funcional por perfil:** Fases 9 a 14.
- **Marco D — Ecossistema integrado:** Fases 15 a 23.
- **Marco E — Produção endurecida e validada:** Fases 24 a 27.
- **Encerramento:** Fase 29.

## Decisões que deverão ser confirmadas com o proprietário

- provedor de hospedagem da API/Blazor/MySQL fora do Azure;
- domínio e plano Cloudflare;
- estratégia de convivência ou corte do app MAUI;
- provedor definitivo de TURN e eventual substituição futura, se necessária, do SMTP ou SMSBarato já adotados;
- necessidade de gravação de chamadas (recomendação inicial: não gravar);
- política LGPD, prazos de retenção e responsáveis administrativos;
- janela, allowlist, contatos de emergência e limites da simulação controlada de DoS para o pentest da Fase 27;
- estratégia de recuperação para contas cujo segredo legado não possa ser migrado com segurança.
