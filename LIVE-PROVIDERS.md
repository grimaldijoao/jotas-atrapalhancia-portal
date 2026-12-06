# Atrapalhâncias ao vivo: Twitch EventSub

O portal C# continua servindo os módulos e falando o protocolo v2 do BizHawk.
Não é necessário abrir portas na máquina de cada streamer. Cada instalação
abre um WebSocket de saída e, após o login já existente, vincula a sessão
ao canal autorizado. A rota temporária identifica o soquete, não o IP.
É aceito um jogo ativo por canal; não existe disparo em sala.

## Configuração

Use um único app Twitch. A conta de bot concede `user:read:chat user:bot`.
No fluxo OAuth dos streamers inclua `channel:bot bits:read channel:manage:redemptions`;
o último escopo é necessário porque o portal cria recompensas do próprio app.
Quem já vinculou a Twitch pode precisar autorizar novamente com os escopos
novos. O código OAuth continua chegando pela rota `POST /twitch/register`
do portal usando a credencial Firebase já existente. Ajuste a lista de
escopos no frontend que inicia esse OAuth (não faz parte deste repo).
O ID da conta de bot é usado para **ler**, não para responder no chat.
Os minijogos e respostas fixas de chat do antigo bot IRC (como
`!emblema` e `!abacaxi`) não são executados pelo novo fluxo.

Configure no servidor, fora do repositório:

| Variável | Uso |
| --- | --- |
| `ATRA_TWITCH_CLIENT_ID` | Client ID do app; padrão: ID que o portal já usava. Deve corresponder ao app do frontend. |
| `ATRA_TWITCH_CLIENT_SECRET` | Segredo do app; aceita o arquivo local `client_secret.txt` como fallback. |
| `ATRA_TWITCH_BOT_ID` | ID numérico da conta do bot que autorizou o app. |
| `ATRA_TWITCH_WEBHOOK_SECRET` | Segredo estável, aleatório, de 32 a 100 caracteres ASCII; mantenha o mesmo entre reinícios. |
| `ATRA_TWITCH_CALLBACK` | URL pública HTTPS/443 com IPv4. Padrão: `https://api.atrapalhancias.com.br/webhooks/twitch`. |
| `ATRA_TWITCH_CHAT_COMMANDS` | Pares `comando=efeito` separados por vírgula; padrão: `jump=jump`. |
| `ATRA_TWITCH_BITS_EFFECT` | Método do módulo a invocar com Bits; se omitido, nenhum efeito de Bits dispara. |
| `ATRA_TWITCH_MIN_BITS` | Piso para o efeito de Bits; padrão: 100. |

Termine TLS no proxy já usado pelo portal, com HTTP na porta interna 8000
e a rota WebSocket `/channel/<id>` na porta interna 5000. Não reescreva o
corpo do webhook nem remova os cabeçalhos da Twitch. Preserve o banco de
produção e as credenciais fora do Git. Nenhum token do Twitch é enviado ao
emulador. `./run-local.sh` continua sem OAuth, banco ou webhooks públicos.

Exemplo de configuração de gatilhos para um ambiente de teste com o módulo
nativo DKC3, sem habilitar dano por Bits nos outros jogos:

```sh
export ATRA_TWITCH_CHAT_COMMANDS='jump=jump,!banana=bananadamagetoggle'
export ATRA_TWITCH_BITS_EFFECT=bananadamagetoggle
export ATRA_TWITCH_MIN_BITS=100
```

Chat e Bits só invocam métodos declarados como efeitos no módulo carregado.
Pontos mapeiam pelo ID da recompensa criada pelo app. Um Cheer não dispara
uma segunda vez pelo chat; cópias de Shared Chat também são ignoradas. A
caixa de entrada é curta e em memória: o portal reconhece o recebimento do
webhook, não a aplicação pelo emulador. Eventos vencidos ou recebidos sem
jogo conectado não são reaplicados e não há estorno automático neste commit.
Para rotação de segredo ou migração de um callback antigo que conflite,
recrie só as inscrições do tipo e canal que está migrando, conferindo o
callback e a condição no painel/API antes de excluir qualquer assinatura.
O portal não apaga assinaturas de outro canal para resolver HTTP 409.

## Adicionar um provedor

Implemente `ILiveProvider` em `Headless/Shared/Providers`: autentique a
entrega no adapter, converta para `LiveEvent` e registre a rota no ponto de
composição (`Program.cs`). Mapeie a conta do portal a um `LiveGameBinding` para aquele provedor.
O vínculo fornece seus `GameTriggers` ao mesmo `LiveEventRouter`. A chave
do roteador inclui provedor e ID do canal: IDs iguais em Twitch e outro
provedor são distintos. Os módulos e o protocolo do BizHawk ficam iguais.

## Verificação

Na raiz: `dotnet run --project tests/LiveEvents`. O teste usa notificações
assinadas localmente, Helix simulada e dois WebSockets reais no mesmo IP.
Para o piloto, autorize dois streamers no servidor de teste e use dois
BizHawks. Faça um comando, um resgate e um Cheer em cada live e confira que
o efeito só chega ao jogo que está vinculado à live de origem.
