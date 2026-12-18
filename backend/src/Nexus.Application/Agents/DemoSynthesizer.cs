using Nexus.Domain;

namespace Nexus.Application.Agents;

/// <summary>
/// Conteúdo determinístico do MODO DEMONSTRAÇÃO. Tudo aqui é explicitamente identificado como simulado
/// ([DEMO] nos títulos, URLs demo.nexus.local, IsDemo = true) e nunca deve ser publicado como conteúdo real.
/// </summary>
public static class DemoSynthesizer
{
    public sealed record DemoTopicTemplate(string Title, ContentCategory Category, string Summary, string[] Facts, string[] Legends, string[] Keywords);

    public static readonly IReadOnlyList<DemoTopicTemplate> Topics =
    [
        new("[DEMO] O Relógio de Bronze da Estação Abandonada (simulado)", ContentCategory.AbandonedPlace,
            "Conteúdo simulado para demonstração do fluxo: uma estação ferroviária abandonada e um relógio de bronze que teria parado às 3h17. Todos os elementos são fictícios.",
            ["A estação foi desativada na década de 1970, segundo o relato simulado.", "O relógio da plataforma permanece no local até hoje, conforme a fonte simulada."],
            ["Moradores dizem que o relógio para sempre que alguém entra na plataforma.", "Uma lenda local afirma que o maquinista retorna à meia-noite."],
            ["estação abandonada", "relógio de bronze", "lenda urbana", "demonstração"]),
        new("[DEMO] O Mapa das Marés de Santa Aurora (simulado)", ContentCategory.Mystery,
            "Conteúdo simulado para demonstração do fluxo: um mapa náutico fictício com marés anotadas à mão e símbolos nunca decifrados.",
            ["O mapa foi doado a um museu fictício em 1984, conforme a fonte simulada.", "As anotações de maré coincidem com registros de naufrágios inventados para este demo."],
            ["Uma lenda marítima afirma que o mapa aponta para uma ilha que só aparece em noites de lua nova."],
            ["mapa antigo", "marés", "mistério marítimo", "demonstração"]),
        new("[DEMO] A Biblioteca Sem Janelas de Valdoria (simulado)", ContentCategory.History,
            "Conteúdo simulado para demonstração do fluxo: uma biblioteca fictícia construída sem janelas para proteger manuscritos da luz.",
            ["A biblioteca foi projetada em 1712 na cidade fictícia de Valdoria.", "O acervo simulado reunia crônicas de navegação copiadas por escribas."],
            ["Reza a lenda que um corredor secreto guardava livros proibidos.", "Há quem diga que os sinos da biblioteca tocavam sozinhos em dias de tempestade."],
            ["biblioteca histórica", "manuscritos", "arquitetura", "demonstração"]),
        new("[DEMO] As Luzes de Corvo Seco (simulado)", ContentCategory.Unexplained,
            "Conteúdo simulado para demonstração do fluxo: luzes fictícias avistadas sobre um vale de neblina, atribuídas a diferentes explicações.",
            ["Relatos simulados descrevem luzes alaranjadas sobre o vale em noites sem lua.", "Uma estação meteorológica fictícia registrou inversão térmica nos dias dos avistamentos."],
            ["Para os moradores, as luzes seriam espíritos de viajantes perdidos na neblina.", "Uma hipótese alternativa é a refração de luzes distantes."],
            ["luzes misteriosas", "fenômeno atmosférico", "vale", "demonstração"]),
    ];

    public static DemoTopicTemplate PickTopic(int existingDemoTopics)
        => Topics[existingDemoTopics % Topics.Count];

    public static string BuildDemoNarration(DemoTopicTemplate topic, string channelName, int targetDurationSeconds)
    {
        var sentences = new List<string>
        {
            $"{topic.Title.Replace("[DEMO] ", "").Replace(" (simulado)", "")}: o que você vai ouvir agora é um exercício simulado de roteiro.",
            "Antes de continuar, vale deixar claro: este é um conteúdo de demonstração do NEXUS, criado sem pesquisa real e sem gasto com APIs.",
            topic.Summary
        };
        sentences.AddRange(topic.Facts.Select(f => $"Segundo a fonte simulada, {char.ToLowerInvariant(f[0])}{f[1..]}"));
        sentences.AddRange(topic.Legends.Select(l => $"Já entre as lendas registradas, {char.ToLowerInvariant(l[0])}{l[1..]}"));
        sentences.Add("A história termina sem uma resposta definitiva, como todo bom mistério de demonstração.");
        sentences.Add("Se este vídeo de teste ajudou a validar o fluxo, comente qual tema você quer ver em uma produção real. E siga o canal para acompanhar os próximos mistérios.");

        var narration = string.Join(" ", sentences);
        // Ajusta o tamanho para ficar próximo do tempo alvo (≈ 2,3 palavras por segundo).
        var targetWords = Math.Max(40, (int)(targetDurationSeconds * 2.3));
        var words = narration.Split(' ', StringSplitOptions.RemoveEmptyEntries).ToList();
        while (words.Count < targetWords)
        {
            var extra = "O mistério permanece aberto e convida cada ouvinte a tirar suas próprias conclusões sobre o caso.";
            words.Add(extra);
            if (words.Count > targetWords + 30) break;
        }
        return string.Join(" ", words.Take(targetWords + 12));
    }

    public static int DemoNarrativePotential() => 82;
}
