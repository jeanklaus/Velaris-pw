# Velaris — launcher do Perfect World 1.7.6

O `Velaris.exe` instala o jogo, mantém tudo atualizado e abre o jogo. É o único arquivo que o jogador baixa.

## Para o jogador

1. Baixe o `Velaris.exe` (página de download do site ou *Releases* deste repositório).
2. Abra. Na primeira vez ele mostra **Instalar o Velaris**: escolha a pasta (padrão `C:\Velaris`) e clique em **Instalar**.
   O launcher se copia para essa pasta, cria os atalhos na Área de Trabalho e no Menu Iniciar e baixa o jogo (~32 GB).
3. Pode fechar no meio: o download continua de onde parou na próxima vez.
4. Depois, é só abrir o atalho **Velaris**: ele confere o que mudou, baixa só isso e o botão **Jogar** abre o jogo.

Requisitos: Windows 10 ou 11 (o .NET Framework 4.8 já vem no Windows), ~33 GB livres, pasta fora de *Arquivos de Programas*.

> O Windows pode mostrar "O Windows protegeu o computador" na primeira vez, porque o executável não tem certificado de
> assinatura de código. Clique em *Mais informações* → *Executar assim mesmo*.

## Como funciona

```
launcher/    Velaris.exe (C#, WinForms, .NET Framework 4.8)
publicar/    publicar.py: gera o manifesto assinado e envia só o que mudou
servidor/    trecho do nginx que serve https://velarisonline.com/jogo/
arte-origem/ arte e fontes do site usadas no launcher
```

O servidor de arquivos tem `manifest.txt` (lista de arquivos com SHA-256 e tamanho), `manifest.txt.sig`, `versao.txt`,
`noticias.txt` e `files/<caminho>`.

1. O launcher baixa o manifesto e confere a **assinatura RSA-3072/SHA-256** com a chave pública embutida no exe
   (`launcher/ChavePublica.cs`). Sem assinatura válida, não baixa nada.
2. Compara cada arquivo com o disco (cache de hashes em `velaris_cache.txt`; só recalcula o que mudou de tamanho/data,
   ou tudo no botão *Verificar arquivos*).
3. Baixa o que falta ou está diferente, **6 arquivos ao mesmo tempo**, retomando downloads interrompidos (`Range`),
   conferindo o SHA-256 de cada um antes de trocar o arquivo.
4. Apaga o que o manifesto manda remover e, se o próprio `Velaris.exe` mudou, troca-se e reabre.
5. **Jogar** abre `element\ELEMENTCLIENT.EXE game:cpw nocheck startbypatcher`. Argumentos extras (`user:`, `pwd:`,
   `role:`) passados ao launcher vão para o jogo; `/jogar` abre o jogo sozinho ao terminar.

Arquivos que o launcher cria na pasta do jogo: `velaris_cache.txt`, `velaris_launcher.log`.
Para testes, um `velaris_servidor.txt` ao lado do exe troca o endereço do servidor.

## Compilar

Precisa do SDK .NET (o jogador não precisa de nada):

```
cd launcher
compilar.bat            → launcher\bin\Release\net48\Velaris.exe
```

`launcher/gerar_arte.py` refaz `Recursos/` (fundo, ícone e fontes) a partir de `arte-origem/`.

## Publicar uma versão

O estado da publicação fica **fora** do repositório (ex.: `C:\Velaris176\publicar\`), com a chave privada.

```
python publicar\publicar.py chaves --ini C:\Velaris176\publicar\publicar.ini     (uma vez só)
python publicar\publicar.py --ini ...                 mostra o que mudou e gera saida\
python publicar\publicar.py --enviar --ini ...        envia por SFTP e ativa o manifesto por último
```

- `[excluir]`: logs, screenshots, `userdata` (dados de cada jogador), o patcher original etc.
- `[inicial]`: arquivos-base que o jogo pode regravar (modelos de personagem da `userdata` etc.). Entram mesmo que
  `[excluir]` os pegue, e o launcher só os cria quando faltam: nunca sobrescreve o que o jogador já tem.
- `[substituir]`: o `Velaris.exe` compilado e o `serverlist.txt` de produção entram sem tocar no cliente de origem.
- `[conferir]`: o publicador recusa se os arquivos principais não forem os da versão aprovada.

**Segurança:** a chave privada nunca vai para o repositório nem para o servidor. Se vazar, gere outra, recompile e
distribua o launcher novo manualmente (o antigo deixa de aceitar os manifestos).

## Licenças

Fontes Cinzel e Inter: SIL Open Font License (`arte-origem/LICENCA-*.txt`).
