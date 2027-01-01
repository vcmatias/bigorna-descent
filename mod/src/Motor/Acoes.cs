using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using Bigorna.Encontro;
using Bigorna.Formato;
using FFG.Core;
using FFG.D3;
using Newtonsoft.Json.Linq;
using UnityEngine;
using static Bigorna.Idioma;

namespace Bigorna.Motor
{
    /// <summary>Acoes dos gatilhos. Alem das do editor: if, fireTrigger, goToObjective, askYesNo, randomVariable, revealRoom, log...</summary>
    public static class Acoes
    {
        /// <summary>Um contador com limite ("max", da contagem do editor): o valor nunca passa dele.</summary>
        static int NoLimite(Dictionary<string, object> p, int valor) { int max = P.Inteiro(p, "max", 0); return max > 0 && valor > max ? max : valor; }

        static readonly List<Transform> _realces = new List<Transform>();
        static readonly List<Transform> _ateARodada = new List<Transform>();

        public static void Executar(List<Dmap.Clausula> lista, Dmap.Gatilho dono)
        {
            if (lista == null) return;
            List<Action> cena = null;   // (v386: o que espera a última cena desta lista acabar)
            for (int i = 0; i < lista.Count; i++)
            {
                var a = lista[i];
                if (a == null || string.IsNullOrEmpty(a.Id)) continue;
                // (v386: uma pergunta posta depois de uma cena, na mesma lista, vem depois dela. A cena espera os avisos da fila (a sala
                //  montada antes da conversa), e a pergunta entrava na fila na frente: a mesa decidia antes de ouvir a conversa)
                if (cena != null && TemPergunta(a, 0))
                {
                    int objeto = Roteiro.ObjetoDaPergunta; var pergunta = DaPergunta(); var mapaDaCena = Roteiro.Mapa;
                    cena.Add(() =>
                    {
                        if (!Roteiro.EmMarcha || !ReferenceEquals(Roteiro.Mapa, mapaDaCena)) return;
                        int antes = Roteiro.ObjetoDaPergunta; Roteiro.ObjetoDaPergunta = objeto; _guardada = pergunta;
                        try { Executar(new List<Dmap.Clausula> { a }, dono); } finally { Roteiro.ObjetoDaPergunta = antes; _guardada = null; }
                    });
                    continue;
                }
                if (a.Id == "wait")
                {
                    float s = Mathf.Max(0f, P.Inteiro(a.Params, "seconds", 1));
                    var resto = lista.Skip(i + 1).ToList();
                    Nucleo.Instancia.StartCoroutine(Depois(s, resto, dono, Roteiro.Mapa));
                    Tabuleiro.FecharLote();
                    Anunciar();
                    return;
                }
                // remocoes seguidas (as salas deixadas para tras) viram uma desmontagem so
                bool remove = a.Id == "removeRoom" || a.Id == "removeTile";
                if (remove) Tabuleiro.IniciarLote();
                try { Uma(a, dono); }
                catch (Exception ex) { Log.Erro("a ação «" + a.Id + "» falhou", ex); }
                if (a.Id == "playScene") { if (_depoisDaCena != null) cena = _depoisDaCena; _depoisDaCena = null; }
                var prox = i + 1 < lista.Count ? lista[i + 1] : null;
                if (remove && !(prox != null && (prox.Id == "removeRoom" || prox.Id == "removeTile"))) Tabuleiro.FecharLote();
            }
            Tabuleiro.FecharLote();
            Anunciar();
        }

        static List<Action> _depoisDaCena;

        /// <summary>v386: de quem é a pergunta que vai abrir, e qual das dele. O mapa marca isso logo antes dela (escolha-N e teste-N, com o
        /// número do objeto, do monstro ou do contador). A resposta chega bem depois, quando outra pergunta já pode ter mudado a marca, ou
        /// vinda de um contador que outro objeto fez andar: por isso o dono e a marca ficam guardados com a pergunta e voltam na resposta.</summary>
        sealed class Pergunta
        {
            public int Objeto = -1, Escolha, Teste; public string Dono;
            public void Responder(int opcao)
            {
                if (Dono != null) { Roteiro.Vars["escolha-" + Dono] = Escolha; Roteiro.Vars["teste-" + Dono] = Teste; }
                Roteiro.Escolheu(opcao, Objeto);
            }
        }
        static string _donoMarcado; static Pergunta _guardada;
        static void MarcarDono(string v)
        {
            if (v == null) return;
            if (v.StartsWith("escolha-", StringComparison.Ordinal)) _donoMarcado = v.Substring(8);
            else if (v.StartsWith("teste-", StringComparison.Ordinal)) _donoMarcado = v.Substring(6);
        }
        static Pergunta DaPergunta()
        {
            var d = _donoMarcado; _donoMarcado = null;
            if (d == null) return _guardada ?? new Pergunta { Objeto = Roteiro.ObjetoDaPergunta };
            return new Pergunta { Dono = d, Escolha = Roteiro.Var("escolha-" + d), Teste = Roteiro.Var("teste-" + d),
                Objeto = int.TryParse(d, out var n) ? n : d == "undefined" ? Roteiro.SemDono : Roteiro.ObjetoDaPergunta };
        }

        /// <summary>v386: a ação abre uma pergunta ou um teste (ela, ou alguma de dentro de um «se»).</summary>
        static bool TemPergunta(Dmap.Clausula a, int prof)
        {
            if (a == null || prof > 8) return false;
            if (a.Id == "showChoice" || a.Id == "showChallenge" || a.Id == "askYesNo" || a.Id == "showVirtueChoice") return true;
            if (a.Id != "if" || a.Params == null) return false;
            foreach (var k in new[] { "then", "else", "actions" }) if ((P.Clausulas(a.Params, k) ?? new List<Dmap.Clausula>()).Any(x => TemPergunta(x, prof + 1))) return true;
            return false;
        }

        static IEnumerator Depois(float s, List<Dmap.Clausula> resto, Dmap.Gatilho dono, Dmap mapa)
        {
            yield return new WaitForSeconds(s);
            while (Jogo.Salvando) yield return null;
            // o resto so corre no mesmo mapa (outro encontro pode ter comecado durante a espera)
            if (Roteiro.EmMarcha && ReferenceEquals(Roteiro.Mapa, mapa)) Executar(resto, dono);
        }

        /// <summary>Herois sorteados numa cena: "@hero1".."@hero4" (quem fala ou quem aparece) viram herois diferentes do grupo,
        /// sorteados a cada vez que a cena toca, pelos personagens variaveis do proprio jogo (STORY_CHARACTER_VARIABLE_HEROn:
        /// retrato e nome do heroi daquela vaga); "{hero1}".."{hero4}" no texto viram o nome deles. Com menos herois que o pedido,
        /// os que faltam repetem os primeiros.</summary>
        static void HeroisSorteados(List<Dcamp.Dialogo> lista)
        {
            var herois = Jogo.Herois; if (herois.Count == 0) return;
            var ordem = Enumerable.Range(0, herois.Count).OrderBy(_ => UnityEngine.Random.value).ToList();
            // "@actor": o heroi que usou o objeto (o ultimo); sem ele, o primeiro sorteado. Os sorteados evitam repeti-lo
            int ator = -1; var quem0 = Encontro.Objetos.QuemUsou;
            if (quem0 != null) ator = herois.FindIndex(h => ReferenceEquals(h, quem0) || h.HeroId == quem0.HeroId);
            if (ator >= 0 && herois.Count > 1) { ordem.Remove(ator); ordem.Add(ator); }
            int Ator() => ator >= 0 ? ator : ordem[0];
            int Vaga(int n) => ordem[(n - 1) % ordem.Count];
            string Id(string quem)
            {
                if (string.Equals(quem, "@actor", StringComparison.OrdinalIgnoreCase)) return "STORY_CHARACTER_VARIABLE_HERO" + (Ator() + 1);
                if (string.IsNullOrEmpty(quem) || !quem.StartsWith("@hero", StringComparison.OrdinalIgnoreCase) || !int.TryParse(quem.Substring(5), out var n) || n < 1) return quem;
                return "STORY_CHARACTER_VARIABLE_HERO" + (Vaga(n) + 1);
            }
            string Texto(string t)
            {
                if (string.IsNullOrEmpty(t) || (t.IndexOf("{hero", StringComparison.OrdinalIgnoreCase) < 0 && t.IndexOf("{actor}", StringComparison.OrdinalIgnoreCase) < 0)) return t;
                t = System.Text.RegularExpressions.Regex.Replace(t, @"\{actor\}", m => Encontro.Herois.NomeDe(herois[Ator()]), System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                return System.Text.RegularExpressions.Regex.Replace(t, @"\{hero(\d)\}", m => Encontro.Herois.NomeDe(herois[Vaga(int.Parse(m.Groups[1].Value))]), System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            }
            bool usou = false;
            foreach (var d in lista)
            {
                var antes = d.Personagem; d.Personagem = Id(d.Personagem); usou |= antes != d.Personagem;
                if (d.Elenco != null) d.Elenco = d.Elenco.Select(Id).Distinct().Where(x => x != d.Personagem).ToList();
                d.Texto = Texto(d.Texto); d.Titulo = Texto(d.Titulo);
                foreach (var o in d.Opcoes ?? new List<Dcamp.Opcao>()) o.Texto = Texto(o.Texto);
            }
            if (usou) Log.Info("  cena com heróis sorteados: " + string.Join(", ", ordem.Take(2).Select(i => herois[i].HeroId).ToArray()));
        }

        /// <summary>Coisas que acontecem na mesa e o app so avisa (dano em heroi, itens...). Sao juntadas num quadro so.</summary>
        static void Anotar(string texto) { Anotar(texto, null); }
        /// <summary>v298: o que a mesa faz numa casa ou numa área vai com as casas destacadas, sem a posição no texto (como no
        /// jogo original); o destaque acende com o quadro e apaga quando ele fecha.</summary>
        static void Anotar(string texto, IEnumerable<Transform> casas)
        {
            if (Roteiro.Pendencias.Count == 0) _casasDaMesa.Clear();
            Roteiro.Pendencias.Add("• " + texto);
            if (casas != null) foreach (var t in casas) if (t != null && !_casasDaMesa.Contains(t)) _casasDaMesa.Add(t);
        }
        static readonly List<Transform> _casasDaMesa = new List<Transform>();
        static IEnumerable<Transform> CasaDe(int[] c) { var t = c != null && c.Length >= 2 ? Tabuleiro.CasaNaGrade(c[0], c[1], c.Length > 2 ? c[2] : 0) : null; if (t != null) yield return t; }
        /// <summary>Uma cena de gatilho espera a fila de avisos: as pecas, os objetos e o texto da sala que abriu vem antes.</summary>
        /// <summary>v247: cenas proprias que um gatilho mandou tocar e ainda esperam os avisos da fila (o fim do encontro espera por
        /// elas: antes, a cena e o fim saiam juntos, e a caixa da cena sobrava para o mapa-mundi, prendendo a fila).</summary>
        public static int CenasPorTocar;

        static IEnumerator CenaDepoisDosAvisos(Dcamp cena, Dcamp.Dialogo primeira, Action fim = null)
        {
            try
            {
                yield return null; yield return null;   // (as acoes seguintes do mesmo gatilho entram na fila primeiro)
                float t0 = Time.unscaledTime;
                while ((Dialogos.Ocupado || Dialogos.NaFila > 0) && Time.unscaledTime - t0 < 120f) yield return null;
                Campanha.Conversa.Tocar(cena, primeira, fim);
            }
            finally { CenasPorTocar = Math.Max(0, CenasPorTocar - 1); }
        }

        /// <summary>A frase do proprio jogo para a acao adicional, no idioma do jogo (a chave UI_ADDITIONAL_ACTION).</summary>
        static string AcaoAdicional() => Jogo.Texto("UI_ADDITIONAL_ACTION", T("O herói pode fazer mais uma ação.", "The hero may perform an additional action."));

        static void Anunciar()
        {
            if (Roteiro.Pendencias.Count == 0) return;
            var texto = T("Apliquem na mesa:\n", "Apply on the table:\n") + string.Join("\n", Roteiro.Pendencias.ToArray());
            Roteiro.Pendencias.Clear();
            var casas = _casasDaMesa.ToList(); _casasDaMesa.Clear();
            var acesas = new List<Transform>();
            Dialogos.Mensagem(texto, () =>
            {
                foreach (var t in acesas) { try { if (t != null) Jogo.Cena?.RemovePersitentHighlight(t); } catch { } }
            }, T("Na mesa", "On the table"), () =>
            {
                if (casas.Count == 0) return;
                var cena = Jogo.Cena; if (cena == null) return;
                // (uma casa já destacada por outra ação fica como está: o quadro só apaga as que ele acendeu)
                foreach (var t in casas) { if (t == null || _realces.Contains(t) || _ateARodada.Contains(t) || _destinos.Contains(t)) continue; try { cena.AddPersistentHighlight(t); acesas.Add(t); } catch { } }
                try { var c = casas.Where(t => t != null).ToList(); if (c.Count > 0) cena.CameraEncounter?.FocusOn(new Vector3(c.Average(t => t.position.x), 0f, c.Average(t => t.position.z))); } catch { }
                Log.Info("  na mesa: " + acesas.Count + " casa(s) destacadas");
            });
        }

        static void Uma(Dmap.Clausula a, Dmap.Gatilho dono)
        {
            var p = a.Params;
            var gc = Jogo.Controle;
            switch (a.Id)
            {
                // ------------------------------------------------ extensoes de fluxo
                case "if":
                {
                    var cond = P.Clausulas(p, "conditions");
                    var entao = P.Clausulas(p, "then") ?? P.Clausulas(p, "actions");
                    var senao = P.Clausulas(p, "else");
                    bool ok = cond == null || cond.All(c => Condicoes.Avaliar(c, dono));
                    Log.Info("  if → " + (ok ? "então" : "senão"));
                    Executar(ok ? entao : senao, dono);
                    break;
                }
                case "fireTrigger":
                case "runTrigger":
                {
                    var g = Roteiro.GatilhoPorId(P.Texto(p, "trigger"));
                    if (g == null) Log.Info("  fireTrigger: gatilho «" + P.Texto(p, "trigger") + "» não existe");
                    else Roteiro.Executar(g, P.Booleano(p, "force", false));
                    break;
                }
                case "goToObjective": Roteiro.IrParaObjetivo(P.Inteiro(p, "n", 1)); break;
                case "randomVariable":
                {
                    var v = P.Texto(p, "var") ?? "sorte";
                    int de = P.Inteiro(p, "min", 1), ate = P.Inteiro(p, "max", 6); if (ate < de) { var t = de; de = ate; ate = t; }
                    Roteiro.Vars[v] = UnityEngine.Random.Range(de, ate + 1);
                    Log.Info("  " + v + " = " + Roteiro.Vars[v] + " (sorteio de " + de + " a " + ate + ")");
                    Roteiro.VarMudou(v);   // v383: o «usar» de um contador e os requisitos olham o numero sorteado
                    break;
                }
                case "subVariable": { var v = P.Texto(p, "var") ?? ""; Roteiro.Vars[v] = NoLimite(p, Roteiro.Var(v) - P.Inteiro(p, "value", 1)); Log.Info("  " + v + " = " + Roteiro.Vars[v]); Roteiro.VarMudou(v); break; }
                case "askYesNo":
                {
                    var v = P.Texto(p, "var") ?? "resposta";
                    var sim = P.Texto(p, "yes") ?? T("Sim", "Yes"); var nao = P.Texto(p, "no") ?? T("Não", "No");
                    var pergunta = DaPergunta();
                    Dialogos.Escolha(P.Texto(p, "text") ?? "?", new List<string> { sim, nao }, i =>
                    {
                        Roteiro.Vars[v] = i == 0 ? 1 : 0;
                        pergunta.Responder(i);
                    });
                    break;
                }
                case "revealRoom": Tabuleiro.Revelar(P.Texto(p, "group")); break;
                case "reopenObject": Objetos.Reabrir(P.Inteiro(p, "interactable", -1)); break;
                case "log": Log.Info("  [mapa] " + (P.Texto(p, "text") ?? "")); break;
                case "tableNote": Anotar(P.Texto(p, "text") ?? ""); break;

                // ------------------------------------------------ inimigos
                case "spawnGroup":
                {
                    var grupo = P.Texto(p, "group");
                    var lista = Roteiro.Mapa.Spawns.Inimigos.Where(e => string.Equals(e.Grupo, grupo, StringComparison.OrdinalIgnoreCase)).ToList();
                    if (lista.Count == 0) { Log.Info("  grupo «" + grupo + "» vazio"); break; }
                    Log.Info("  entra o grupo «" + grupo + "» (" + lista.Count + ")");
                    Inimigos.EntrarAgora(lista);
                    break;
                }
                case "spawnEnemyAt":
                {
                    var id = P.Texto(p, "enemy");
                    if (string.IsNullOrEmpty(id)) break;
                    int n = Math.Max(1, P.Inteiro(p, "count", 1));
                    var lista = new List<Dmap.Inimigo>();
                    for (int i = 0; i < n; i++) lista.Add(new Dmap.Inimigo { Id = id, Pos = P.Celula(p), Grupo = P.Texto(p, "group"), Tier = P.Inteiro(p, "tier", 0) });
                    Inimigos.EntrarAgora(lista);
                    break;
                }
                case "spawnRandom":
                {
                    int n = Math.Max(1, P.Inteiro(p, "count", 2));
                    var area = P.Area(p);
                    // sai da reserva (spawn pool) quando ha uma; senao, dos inimigos que o mapa ja tem
                    var modelos = Inimigos.Reserva.Count > 0 ? Inimigos.Reserva.Distinct().ToList() : Roteiro.Mapa.Spawns.Inimigos.Where(e => !Balanceado.EhVaga(e)).Select(e => e.Id).Where(x => !string.IsNullOrEmpty(x)).Distinct().ToList();
                    if (modelos.Count == 0) { Anotar(TF("Entram {0} inimigos aleatórios", "{0} random enemies enter", n) + (area != null ? T(" na área destacada", " in the highlighted area") : ""), area != null ? TransformsDe(p).ToList() : null); break; }
                    var lista = new List<Dmap.Inimigo>();
                    var vaoEntrar = new Dictionary<EnemyTypes, int>();
                    for (int i = 0; i < n; i++)
                    {
                        int[] pos = area != null ? new[] { UnityEngine.Random.Range(area[0], area[2] + 1), UnityEngine.Random.Range(area[1], area[3] + 1) } : null;
                        // so tipos com figura livre (miniaturas das caixas menos as em jogo), como o jogo
                        var livres = modelos.Select(id => UserCollectionManager.GetEnemy(id, false)).Where(m => m != null && Balanceado.FigurasLivres(m.Type, vaoEntrar) > 0).ToList();
                        if (livres.Count == 0) { Log.Info("  spawnRandom: sem figuras livres para mais monstros"); break; }
                        var esc = livres[UnityEngine.Random.Range(0, livres.Count)];
                        vaoEntrar[esc.Type] = (vaoEntrar.TryGetValue(esc.Type, out var ja) ? ja : 0) + 1;
                        lista.Add(new Dmap.Inimigo { Id = esc.Id, Pos = pos, Grupo = P.Texto(p, "group") });
                    }
                    Inimigos.EntrarAgora(lista);
                    break;
                }
                case "removeEnemy":
                {
                    // Bigorna: "slot" = grupo#indice aponta para UM inimigo em particular do mapa
                    var slot = P.Texto(p, "slot");
                    if (!string.IsNullOrEmpty(slot))
                    {
                        int h = slot.LastIndexOf('#');
                        var grupo = h >= 0 ? slot.Substring(0, h) : slot;
                        int k = h >= 0 && int.TryParse(slot.Substring(h + 1), out var kk) ? kk : 0;
                        var alvo = Inimigos.VivoDaEntrada(grupo, k, Roteiro.Mapa.Spawns.Inimigos);
                        if (alvo == null) { Log.Info("  removeEnemy: o inimigo " + slot + " não está no tabuleiro; nada acontece"); break; }
                        Tirar(alvo);
                        break;
                    }
                    foreach (var e in Inimigos.Vivos(P.Texto(p, "enemy"), P.Texto(p, "group")).ToList()) Tirar(e);
                    break;
                }
                case "removeGroup":
                    foreach (var e in Inimigos.Vivos(null, P.Texto(p, "group")).ToList()) Tirar(e);
                    break;
                case "removeAllEnemies":
                    foreach (var e in Jogo.Inimigos) Tirar(e);
                    break;
                case "damageEnemy":
                case "healEnemy":
                {
                    int n = P.Inteiro(p, "amount", P.Inteiro(p, "n", 5));
                    bool cura = a.Id == "healEnemy";
                    // "all": cada inimigo que casa recebe (brasas espalhadas, cura do grupo); sem ele, so o mais ferido
                    var vivos = Inimigos.Vivos(P.Texto(p, "enemy"), P.Texto(p, "group")).OrderBy(x => x.Health).ToList();
                    if (!P.Booleano(p, "all", false)) vivos = vivos.Take(1).ToList();
                    if (vivos.Count == 0) { Log.Info("  " + a.Id + ": nenhum inimigo assim"); break; }
                    foreach (var alvo in vivos)
                    {
                        int antes = alvo.Health;
                        int depois = Mathf.Clamp(antes + (cura ? n : -n), -99, alvo.StartingHealth);
                        alvo.Health = depois;
                        Log.Info("  " + a.Id + " «" + alvo.ModelId + "»: " + antes + " → " + depois);
                        if (depois <= 0) Morrer(alvo);
                    }
                    Jogo.Sujo();
                    break;
                }
                case "applyConditionEnemy":
                case "applyConditionGroup":
                {
                    var estado = P.Texto(p, "condition");
                    foreach (var e in Inimigos.Vivos(P.Texto(p, "enemy"), P.Texto(p, "group"))) Estado(e, estado, true);
                    Jogo.Sujo();
                    break;
                }
                case "escort":
                    // a escolta: o protegido passa a ser alvo possivel dos monstros (os cacadores sempre; os outros, pela chance)
                    Escolta.Comecar(P.Texto(p, "name"), P.Inteiro(p, "chance", 25), P.Textos(p, "hunters") ?? new List<string>());
                    break;
                case "escortEnd": Escolta.Parar(); break;
                case "targetProtected":
                    // um protegido como alvo dos monstros de um grupo (ou de todos), com uma chance por rodada
                    Escolta.Mirar(P.Texto(p, "name"), P.Inteiro(p, "chance", 25), P.Texto(p, "group"));
                    break;
                case "targetProtectedEnd": Escolta.PararDe(P.Texto(p, "name")); break;
                case "moveObject":
                {
                    var c = P.Celula(p); if (c == null) break;
                    Objetos.Mover(P.Inteiro(p, "interactable", -1), c[0], c[1], P.Inteiro(p, "level", 0), P.Inteiro(p, "rot", -1));
                    break;
                }
                case "enemyBonus":
                {
                    // o campeao perde (ou ganha) um traco: ataque e defesa de quem casa
                    int at = P.Inteiro(p, "attack", 0), df = P.Inteiro(p, "defense", 0);
                    foreach (var e in Inimigos.Vivos(P.Texto(p, "enemy"), P.Texto(p, "group"))) { e.BaseAttack = Math.Max(0, e.BaseAttack + at); e.Defense = Math.Max(0, e.Defense + df); Log.Info("  enemyBonus «" + e.ModelId + "»: ataque " + e.BaseAttack + ", defesa " + e.Defense); }
                    Jogo.Sujo();
                    break;
                }
                case "clearConditions":
                    foreach (var e in Inimigos.Vivos(P.Texto(p, "enemy"), P.Texto(p, "group")))
                        foreach (SerializedEnemy.BoolFields campo in Enum.GetValues(typeof(SerializedEnemy.BoolFields)))
                            if ((int)campo < 100 && campo != SerializedEnemy.BoolFields.IsNamed) SerializedEnemy.SetBoolField(e, campo, false);
                    Jogo.Sujo();
                    break;
                case "addWeakness":
                case "addResistance":
                {
                    if (!Enum.TryParse<DamageTraits>(P.Texto(p, "trait") ?? "", true, out var traco)) { Anotar((a.Id == "addWeakness" ? T("Fraqueza", "Weakness") : T("Resistência", "Resistance")) + ": " + P.Texto(p, "trait")); break; }
                    var tipo = a.Id == "addWeakness" ? EnemyTraitType.Weakness : EnemyTraitType.Resistance;
                    foreach (var e in Inimigos.Vivos(P.Texto(p, "enemy"), P.Texto(p, "group")))
                        e.AdditionalWeaknessesAndResistances.Add(new AppliedDamageTrait(tipo, traco));
                    Jogo.Sujo();
                    break;
                }
                case "renameEnemy":
                {
                    var nome = P.Texto(p, "name");
                    foreach (var e in Inimigos.Vivos(P.Texto(p, "enemy"), P.Texto(p, "group"))) { e.KeyName = nome; e.IsNamed = true; }
                    Jogo.Sujo();
                    break;
                }
                case "reduceThreat": Anotar(T("Reduzam a ameaça em ", "Reduce the threat by ") + P.Inteiro(p, "amount", 2)); break;
                case "setEnemyTarget": Anotar(TF("«{0}» passa a mirar {1}", "“{0}” now targets {1}", P.Texto(p, "enemy"), P.Texto(p, "hero"))); break;
                case "showEnemyActivation": Anotar(TF("Ativação de «{0}»", "Activation of “{0}”", P.Texto(p, "enemy"))); break;
                case "enemyDropsLoot": Anotar(TF("«{0}» deixa cair espólios ({1} pontos)", "“{0}” drops loot ({1} points)", P.Texto(p, "enemy"), P.Inteiro(p, "points", 3))); break;
                case "addEnemyToReserve":
                case "removeEnemyFromReserve":
                {
                    var idModelo = P.Texto(p, "enemy") ?? "";
                    if (a.Id == "addEnemyToReserve") { if (!Inimigos.Reserva.Contains(idModelo)) Inimigos.Reserva.Add(idModelo); }
                    else Inimigos.Reserva.RemoveAll(x => string.Equals(x, idModelo, StringComparison.OrdinalIgnoreCase));
                    Log.Info("  reserva: " + string.Join(", ", Inimigos.Reserva.ToArray()));
                    // o pool do Bigorna e o que PODE sair; a "reserve list" do jogo e o contrario (segura figuras para depois):
                    // nada vai para ela
                    break;
                }
                case "addItemToPool": Butim.MudarPool(P.Texto(p, "item"), false); break;
                case "removeItemFromPool": Butim.MudarPool(P.Texto(p, "item"), true); break;
                case "blockRandomSpawn": case "unblockRandomSpawn": break;

                // ------------------------------------------------ herois (ficam na mesa)
                case "damageHeroes": Anotar(TF("Cada herói sofre {0} de dano", "Each hero suffers {0} damage", P.Inteiro(p, "amount", 2))); break;
                case "damageHero": Anotar(NomeHeroi(P.Texto(p, "hero")) + TF(" sofre {0} de dano", " suffers {0} damage", P.Inteiro(p, "amount", 2))); break;
                case "damageRandomHero":
                {
                    var herois = Jogo.Herois;
                    var h = herois.Count > 0 ? herois[UnityEngine.Random.Range(0, herois.Count)] : null;
                    Anotar((h != null ? Herois.NomeDe(h) : T("Um herói", "A hero")) + TF(" sofre {0} de dano", " suffers {0} damage", P.Inteiro(p, "amount", 1)));
                    break;
                }
                case "healHeroes": Anotar(TF("Cada herói recupera {0} de vida", "Each hero recovers {0} health", P.Inteiro(p, "amount", 2))); break;
                case "moveHeroes":
                {
                    // entra na fila de avisos: depois das pecas e dos objetos da sala que abriu, antes dos inimigos (que esperam a
                    // fila esvaziar). As casas de destino se acendem com o aviso (ate a proxima rodada ou o proximo "mover herois")
                    var pares = P.Lista(p, "spots"); var niveis = P.Lista(p, "levels");
                    var casas = new List<int[]>();
                    // (v345: uma casa por destino, no nível dela; antes, a casa acendia em todos os níveis do tabuleiro naquele x,y)
                    var spots = new List<int[]>();
                    if (pares != null) for (int k = 0; k + 1 < pares.Count; k += 2) { casas.Add(new[] { pares[k], pares[k + 1], pares[k], pares[k + 1] }); spots.Add(new[] { pares[k], pares[k + 1], niveis != null && k / 2 < niveis.Count ? niveis[k / 2] : -1 }); }
                    if (casas.Count == 0) { var ar = P.Area(p); if (ar != null) casas.Add(ar); }
                    var txt = P.Texto(p, "text");
                    var texto = !string.IsNullOrEmpty(txt) ? txt : casas.Count > 0 ? T("Movam os heróis para as casas destacadas (um herói por casa; se faltar casa, na casa livre mais próxima).", "Move the heroes to the highlighted spaces (one hero per space; if there are not enough, to the nearest empty space).") : T("Movam todos os heróis para o lugar indicado.", "Move all heroes to the indicated place.");
                    Dialogos.Mensagem(texto, null, T("Na mesa", "On the table"), () =>
                    {
                        LimparDestinos();
                        var cena = Jogo.Cena; int n = 0;
                        if (cena != null && spots.Count > 0)
                            foreach (var sp in spots)
                            {
                                // (sem nível no mapa: a casa mais baixa das peças que estão na mesa)
                                var tr = Encontro.Tabuleiro.CasaNaGrade(sp[0], sp[1], sp[2] >= 0 ? sp[2] : 0);
                                if (tr == null || _destinos.Contains(tr)) continue;
                                try { cena.AddPersistentHighlight(tr); _destinos.Add(tr); n++; } catch { }
                            }
                        else if (cena != null)
                            foreach (var ar in casas)
                                foreach (var tr in TransformsDe(new Dictionary<string, object> { { "area", new List<object> { ar[0], ar[1], ar[2], ar[3] } } }))
                                { try { cena.AddPersistentHighlight(tr); _destinos.Add(tr); n++; } catch { } }
                        try { if (casas.Count > 0) cena?.CameraEncounter?.FocusOn(new Vector3(casas[0][0], 0f, -casas[0][1])); } catch { }
                        Log.Info("  mover heróis: " + n + " casa(s) de destino destacadas");
                    });
                    break;
                }
                case "moveHero": { var c = P.Celula(p); Anotar(T("Movam ", "Move ") + NomeHeroi(P.Texto(p, "hero")) + (c != null ? T(" para a casa destacada", " to the highlighted space") : T(" para o lugar indicado", " to the indicated place")), CasaDe(c).ToList()); if (c != null) Log.Info("  mover herói para " + c[0] + "," + c[1]); break; }
                case "setHeroOnFire": Anotar(NomeHeroi(P.Texto(p, "hero")) + T(" pega fogo", " catches fire")); break;

                // ------------------------------------------------ butim
                case "giveLoot": { var it = P.Texto(p, "loot") ?? P.Texto(p, "item") ?? ""; if (it.Length > 0) Roteiro.Vars["item-" + it] = 1; Butim.Entregar(new Dmap.Butim { Modo = "explicit", Itens = new List<string> { it } }, null); break; }
                case "giveRandomLoot": Butim.Entregar(new Dmap.Butim { Modo = "random", Pontos = P.Inteiro(p, "points", 3), Ouro = P.Inteiro(p, "gold", 0), Tracos = P.Textos(p, "traits") ?? new List<string>() }, null); break;
                case "giveMaterials": Butim.DarMateriais(P.Inteiro(p, "amount", 2), null); break;
                case "removeGold": Butim.TirarOuro(P.Inteiro(p, "amount", 10), null); break;
                case "removeRandomMaterial": Butim.TirarMateriais(P.Inteiro(p, "amount", 1), null); break;
                case "giveGold": Butim.Entregar(new Dmap.Butim { Modo = "explicit", Ouro = P.Inteiro(p, "amount", 10) }, null); break;
                case "giveRandomItem": Butim.Entregar(new Dmap.Butim { Modo = "random", Quantos = Math.Max(1, P.Inteiro(p, "count", 1)), Ouro = P.Inteiro(p, "gold", 0) }, null); break;
                // a loja e o arsenal da cidade no meio do mapa (janelas do mod; a fila de avisos espera elas fecharem)
                case "openShop": Mercado.Abrir(p); break;
                case "openArmory": Arsenal.Abrir(p); break;
                case "openCrafting": Forja.Abrir(p); break;
                case "removeItem": Anotar(TF("Percam o item «{0}»", "Lose the item “{0}”", Butim.NomeItem(P.Texto(p, "loot")))); break;
                case "giveRecipe": Anotar(TF("Aprendem a receita «{0}»", "Learn the recipe “{0}”", P.Texto(p, "recipe"))); break;
                case "removeMaterials": Anotar(TF("Gastem {0} de «{1}»", "Spend {0} “{1}”", P.Inteiro(p, "amount", 1), P.Texto(p, "material"))); break;

                // ------------------------------------------------ tabuleiro
                case "revealTiles": Tabuleiro.Revelar(P.Texto(p, "group")); break;
                case "removeRoom": Tabuleiro.RemoverGrupo(P.Texto(p, "group")); break;
                case "removeTile": Tabuleiro.RemoverPeca(P.Inteiro(p, "tile", -1), P.Booleano(p, "keep", false)); break;
                case "moveTile": { var c = P.Celula(p, "pos"); if (c != null) Tabuleiro.MoverPeca(P.Inteiro(p, "tile", -1), c[0], c[1], P.Inteiro(p, "rot", 0), P.Inteiro(p, "level", 0)); break; }
                case "setVar": Roteiro.Vars[P.Texto(p, "var") ?? ""] = P.Inteiro(p, "value", 1); MarcarDono(P.Texto(p, "var")); break;
                case "announceMission": Roteiro.AnunciarMissao(P.Texto(p, "mission")); break;
                case "blockCells":
                case "unblockCells":
                {
                    var cena = Jogo.Cena; if (cena == null) break;
                    int n = 0;
                    foreach (var casa in CasasDe(p)) { if (a.Id == "blockCells") cena.AddDynamicBlockingPosition(casa); else cena.RemoveDynamicBlockingPosition(casa); n++; }
                    Log.Info("  " + a.Id + ": " + n + " casa(s)");
                    break;
                }
                case "openDoor": Objetos.Usar(P.Inteiro(p, "interactable", -1)); break;
                case "closeDoor": Objetos.Reabrir(P.Inteiro(p, "interactable", -1)); break;
                case "setInteractable": Objetos.Mostrar(P.Inteiro(p, "interactable", -1), P.Booleano(p, "enabled", true)); break;
                case "showObject": Objetos.Mostrar(P.Inteiro(p, "interactable", -1), true); break;
                case "hideObject": Objetos.Mostrar(P.Inteiro(p, "interactable", -1), false); break;
                // o objeto fica na mesa, mas ja nao se usa (um teste cumulativo que enfim passou)
                case "spendObject": { var po = Objetos.Pegar(P.Inteiro(p, "interactable", -1)); if (po != null) { po.Usado = true; Log.Info("  objeto «" + po.Rotulo + "» gasto");
                        // (v382: a ficha de interação gasta sai da mesa, como no uso de uma vez; com texto de gasto ou da Oficina, fica)
                        if (string.Equals(po.Dados?.Tipo, "InteractToken", StringComparison.OrdinalIgnoreCase) && string.IsNullOrEmpty(po.Dados?.TextoGasto) && string.IsNullOrEmpty(po.Dados?.Proprio)) Objetos.Mostrar(po, false, true); } break; }
                case "startFire": { var ar = P.Area(p); Anotar(ar != null ? T("Fogo na área destacada", "Fire in the highlighted area") : T("Fogo na área indicada", "Fire in the indicated area"), ar != null ? TransformsDe(p).ToList() : null); if (ar != null) Log.Info("  fogo em " + ar[0] + "," + ar[1] + " a " + ar[2] + "," + ar[3]); break; }
                case "highlightArea":
                {
                    var cena = Jogo.Cena; if (cena == null) break;
                    int n = 0;
                    // "untilRound": o aviso de onde algo vai surgir (o sino): apaga quando a proxima rodada comecar
                    var lista = P.Booleano(p, "untilRound", false) ? _ateARodada : _realces;
                    foreach (var tr in TransformsDe(p)) { cena.AddPersistentHighlight(tr); lista.Add(tr); n++; }
                    Log.Info("  realçadas " + n + " casa(s)");
                    break;
                }
                case "clearHighlights": LimparRealces(); break;
                case "outlineObject":
                {
                    var o = Objetos.Pegar(P.Inteiro(p, "interactable", -1));
                    if (o?.Corpo != null) Jogo.Cena?.AddOutline(o.Corpo);
                    break;
                }

                // ------------------------------------------------ narrativa
                case "showMessage":
                {
                    var texto = Roteiro.ComContadores(P.Texto(p, "text"));
                    // "additionalAction": the game's own sentence ("You may perform an additional action"), in its language
                    if (P.Booleano(p, "additionalAction", false)) texto = (string.IsNullOrEmpty(texto) ? "" : texto + "\n\n") + AcaoAdicional();
                    Dialogos.Mensagem(texto, null, P.Texto(p, "title"));
                    break;
                }
                case "additionalAction": Dialogos.Mensagem(AcaoAdicional()); break;
                case "showChoice":
                {
                    var opcoes = P.Textos(p, "options") ?? new List<string>(); var pergunta = DaPergunta();
                    if (opcoes.Count == 0) { Dialogos.Mensagem(P.Texto(p, "text")); break; }
                    // "once": para cada resposta, a variavel que diz que ela ja foi escolhida (uma busca: cada opcao uma vez so)
                    var umaVez = P.Textos(p, "once");
                    List<bool> ativas = null;
                    if (umaVez != null && umaVez.Count > 0)
                    {
                        ativas = opcoes.Take(5).Select((_, i) => i >= umaVez.Count || string.IsNullOrEmpty(umaVez[i]) || Roteiro.Var(umaVez[i]) == 0).ToList();
                        if (!ativas.Any(a => a))
                        {
                            Dialogos.Mensagem(P.Texto(p, "empty") ?? T("Nada mais a fazer aqui.", "Nothing more to do here."));
                            break;
                        }
                    }
                    Dialogos.Escolha(P.Texto(p, "text") ?? "", opcoes.Take(5).ToList(), i => pergunta.Responder(i), null, ativas);
                    break;
                }
                case "showChallenge":
                {
                    // os testes como no jogo:
                    // - aberto: o quadro diz quantos sucessos são precisos; os jogadores rolam na mesa e dizem se passaram
                    //   ("Passou" / "Falhou", as palavras do jogo);
                    // - secreto: os jogadores informam quantos sucessos tiraram, sem saber quantos são precisos;
                    // - acumulado: os sucessos de cada tentativa somam (uma fechadura, uma porta pesada) até chegar ao total
                    var pergunta = DaPergunta(); int objeto = pergunta.Objeto;
                    int alvo = P.Inteiro(p, "successes", 0);
                    if (alvo <= 0)
                    {
                        switch ((P.Texto(p, "difficulty") ?? "standard").Trim().ToLowerInvariant())
                        { case "easy": alvo = 1; break; case "hard": alvo = 3; break; case "extreme": alvo = 4; break; default: alvo = 2; break; }
                    }
                    bool secreto = P.Booleano(p, "secret", false);
                    bool acumulado = P.Booleano(p, "cumulative", false);
                    string chave = "acum-" + (P.Texto(p, "id") ?? objeto.ToString());
                    var atributo = P.Texto(p, "attribute");
                    int meta = alvo;
                    Action<bool> resultado = ok =>
                    {
                        Roteiro.Vars["ultimoDesafio"] = ok ? 1 : 0;
                        Log.Info("  teste: " + (ok ? "sucesso" : "fracasso"));
                        pergunta.Responder(ok ? 0 : 1);
                    };
                    if (Menu.Depuracao.PassarTeste) { Log.Info("  [teste] o teste passa sozinho"); Roteiro.Vars["ultimosSucessos"] = meta; if (acumulado) Roteiro.Vars[chave] = 0; resultado(true); break; }
                    if (!secreto && !acumulado)
                    {
                        var textoA = (P.Texto(p, "text") ?? T("Teste", "Test")) + "\n\n" + (string.IsNullOrEmpty(atributo) ? TF("Precisam de <b>{0}</b> sucesso(s). Façam o teste na mesa e digam se passaram.", "You need <b>{0}</b> success(es). Make the test on the table and say whether you passed.", alvo)
                            : TF("Teste de <b>{0}</b>: precisam de <b>{1}</b> sucesso(s). Façam o teste na mesa e digam se passaram.", "<b>{0}</b> test: you need <b>{1}</b> success(es). Make the test on the table and say whether you passed.", atributo, alvo));
                        Dialogos.Escolha(textoA, new List<string> { Jogo.Texto("UI_PASS", T("Passou", "Pass")), Jogo.Texto("UI_FAIL", T("Falhou", "Fail")) }, i => { Roteiro.Vars["ultimosSucessos"] = i == 0 ? meta : 0; resultado(i == 0); });
                        break;
                    }
                    int antes = acumulado ? Roteiro.Var(chave) : 0;
                    var texto = (P.Texto(p, "text") ?? T("Teste", "Test")) + "\n\n" + (string.IsNullOrEmpty(atributo) ? T("Teste de habilidade", "Skill test") : TF("Teste de <b>{0}</b>", "<b>{0}</b> test", atributo))
                        + (secreto ? T(" (o número de sucessos necessários é secreto).", " (the number of successes needed is secret).") : acumulado ? TF(": precisam de <b>{0}</b> sucesso(s) no total (já têm {1}).", ": you need <b>{0}</b> success(es) in total (you have {1}).", alvo, antes) : TF(": precisam de <b>{0}</b> sucesso(s).", ": you need <b>{0}</b> success(es).", alvo))
                        + "\n" + T("Façam o teste na mesa e informem quantos sucessos obtiveram.", "Make the test on the table and enter how many successes you got.");
                    Dialogos.Desafio(texto, n =>
                    {
                        int total = acumulado ? antes + Math.Max(0, n) : n;
                        bool ok = total >= meta;
                        if (acumulado) Roteiro.Vars[chave] = ok ? 0 : total;
                        Roteiro.Vars["ultimosSucessos"] = n;
                        Log.Info("  teste: " + n + " sucesso(s)" + (acumulado ? ", " + total + " no total" : "") + ", precisava de " + meta + (secreto ? " (secreto)" : ""));
                        string msg = ok ? T("<b>Sucesso!</b>", "<b>Success!</b>") + (secreto ? "" : " (" + total + T(" de ", " of ") + meta + ")")
                            : acumulado ? T("<b>Ainda não.</b> O esforço conta: vocês estão mais perto", "<b>Not yet.</b> The effort counts: you are closer") + (secreto ? "" : " (" + total + T(" de ", " of ") + meta + ")") + T(". Tentem de novo.", ". Try again.")
                            : T("<b>Fracasso.</b>", "<b>Failure.</b>") + (secreto ? "" : " (" + n + T(" de ", " of ") + meta + ")");
                        Dialogos.Mensagem(msg, null, T("Teste", "Test"));
                        resultado(ok);
                    });
                    break;
                }
                case "showVirtueChoice":
                {
                    var pergunta = DaPergunta();
                    Dialogos.Escolha(P.Texto(p, "text") ?? "", new List<string> { P.Texto(p, "option1") ?? T("Primeira virtude", "First virtue"), P.Texto(p, "option2") ?? T("Segunda virtude", "Second virtue") }, i => pergunta.Responder(i));
                    break;
                }
                case "setObjectiveText": Roteiro.DefinirTextoObjetivo(P.Texto(p, "text") ?? "", P.Booleano(p, "final", false)); break;
                case "playCutscene": if (!Cinematica.Tocar(P.Texto(p, "cutscene"))) Log.Info("  playCutscene: não achei a cena «" + P.Texto(p, "cutscene") + "»"); break;

                // ------------------------------------------------ camera e som
                case "focusCamera": { var c = P.Celula(p); if (c != null) Jogo.Cena?.CameraEncounter?.FocusOn(Jogo.Mundo(c)); break; }
                case "resetCamera": Jogo.Cena?.CameraEncounter?.FocusOn(Jogo.Encontro?.BoundsOrigin ?? Vector3.zero); break;
                case "playMusic": Log.Info("  playMusic ainda não é suportado (" + P.Texto(p, "track") + ")"); break;
                case "playSound": { var arq = P.Texto(p, "file"); if (!string.IsNullOrEmpty(arq)) VozesProprias.TocarArquivo(arq); else Sons.Tocar(P.Texto(p, "sound") ?? "Place_Generic"); break; }
                case "startRoundTimer": Roteiro.IniciarCronometro(P.Texto(p, "timer"), P.Inteiro(p, "every", 2), P.Inteiro(p, "times", 0), P.Inteiro(p, "interactable", -1)); break;
                case "stopRoundTimer": Roteiro.PararCronometro(P.Texto(p, "timer")); break;
                case "playScene":
                {
                    // uma cena de caixas escrita no gatilho (como as cenas do story flow), tocada pelo mesmo quadro narrativo
                    object bruto = null; p?.TryGetValue("dialogues", out bruto);
                    var lista = (bruto as JArray)?.ToObject<List<Dcamp.Dialogo>>() ?? new List<Dcamp.Dialogo>();
                    lista.RemoveAll(d => d == null);
                    // como no Dcamp.Carregar: listas nulas no JSON viram vazias (a Conversa as percorre)
                    foreach (var d in lista) { d.Elenco = d.Elenco ?? new List<string>(); d.Opcoes = d.Opcoes ?? new List<Dcamp.Opcao>(); d.Opcoes.RemoveAll(o => o == null); d.Acoes = d.Acoes ?? new List<JObject>(); foreach (var o in d.Opcoes) o.Entao = o.Entao ?? new List<JObject>(); }
                    if (lista.Count == 0) { Log.Info("  playScene: a cena não tem caixas"); break; }
                    HeroisSorteados(lista);
                    var cena = new Dcamp { Dialogos = lista, Caminho = Roteiro.Mapa?.Caminho };
                    var primeira = cena.DialogoPorId(P.Texto(p, "start")) ?? lista[0];
                    Log.Info("  cena própria: " + lista.Count + " caixa(s), começa em «" + primeira.Id + "»");
                    // (depois dos avisos ja na fila ou que entram neste mesmo gatilho: a sala que abriu e montada antes da cena)
                    // (v314: "scene": o nome da cena; quando ela acaba, dispara o evento sceneEnd com esse nome, e o que vem depois
                    //  dela no mapa, como o texto da primeira sala depois da cena de abertura, espera por ele)
                    var nomeDaCena = P.Texto(p, "scene");
                    var esperam = _depoisDaCena = new List<Action>();
                    Action fimDaCena = () =>
                    {
                        if (!string.IsNullOrEmpty(nomeDaCena)) try { Roteiro.FimDaCena(nomeDaCena); } catch (Exception ex) { Log.Erro("sceneEnd", ex); }
                        foreach (var f in esperam) try { f(); } catch (Exception ex) { Log.Erro("depois da cena", ex); }
                    };
                    if (Nucleo.Instancia != null) { CenasPorTocar++; Nucleo.Instancia.StartCoroutine(CenaDepoisDosAvisos(cena, primeira, fimDaCena)); } else Campanha.Conversa.Tocar(cena, primeira, fimDaCena);
                    break;
                }
                case "playVideo":
                {
                    string arq = null;
                    try { arq = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(Roteiro.Mapa?.Caminho ?? "") ?? "", System.IO.Path.GetFileName(P.Texto(p, "file") ?? "")); } catch { }
                    VideoProprio.Tocar(arq, null);
                    break;
                }

                // ------------------------------------------------ fluxo
                case "initVariable": Roteiro.Vars[P.Texto(p, "var") ?? ""] = P.Inteiro(p, "value", 0); Log.Info("  " + P.Texto(p, "var") + " começa em " + P.Inteiro(p, "value", 0)); break;
                case "setCampaignVar":
                {
                    // variavel da campanha (sobrevive ao mapa): "unlock a campaign map" libera um no do story flow
                    var v = P.Texto(p, "var"); var est = Campanha.Campanha.Estado;
                    if (string.IsNullOrEmpty(v) || est == null) { Log.Info("  setCampaignVar: sem campanha aberta"); break; }
                    est.PorVar(v, P.Inteiro(p, "value", 1)); Log.Info("  campanha: " + v + " = " + P.Inteiro(p, "value", 1));
                    break;
                }
                case "changeCampaignVar":
                {
                    // v377: somar, tirar, definir ou somar outra variavel da campanha (nunca abaixo de 0 nem acima do maximo)
                    var v = P.Texto(p, "var"); var est = Campanha.Campanha.Estado;
                    if (string.IsNullOrEmpty(v) || est == null || !Campanha.Campanha.NoMapa) { Log.Info("  changeCampaignVar: sem campanha aberta"); break; }
                    est.Mudar(v, P.Texto(p, "op", "add"), P.Inteiro(p, "value", 1), P.Texto(p, "other"), P.Inteiro(p, "to", 0));
                    Roteiro.VarMudou("campaign:" + v);   // (o «usar» de uma variavel da campanha olha a mudanca)
                    break;
                }
                case "setVariable": Roteiro.Vars[P.Texto(p, "var") ?? ""] = NoLimite(p, P.Inteiro(p, "value", 1)); Log.Info("  " + P.Texto(p, "var") + " = " + P.Inteiro(p, "value", 1)); Roteiro.VarMudou(P.Texto(p, "var")); break;
                case "addVariable": { var v = P.Texto(p, "var") ?? ""; Roteiro.Vars[v] = NoLimite(p, Roteiro.Var(v) + P.Inteiro(p, "value", 1)); Log.Info("  " + v + " = " + Roteiro.Vars[v]); Roteiro.VarMudou(v); break; }
                case "enableTrigger": Roteiro.Ligar(P.Texto(p, "trigger"), true); break;
                case "disableTrigger": Roteiro.Ligar(P.Texto(p, "trigger"), false); break;
                case "completeObjective": Roteiro.Avancar(); break;
                case "winEncounter": Roteiro.Completar(true); break;
                case "loseEncounter": case "failMission": Roteiro.Completar(false); break;

                default:
                    Log.Info("  ação «" + a.Id + "» desconhecida; ignorada");
                    break;
            }
        }

        static string NomeHeroi(string id)
        {
            var h = Herois.Por(id);
            return h != null ? Herois.NomeDe(h) : (string.IsNullOrEmpty(id) ? T("o herói indicado", "the indicated hero") : id);
        }

        static void Tirar(SerializedEnemy e)
        {
            Roteiro.Retirado(e.GUID);
            Inimigos.Tirar(e);
            Log.Info("  retirado «" + e.ModelId + "» (sem contar como derrotado)");
        }

        /// <summary>Modo de teste: da o monstro por derrotado, como se tivesse caido em combate.</summary>
        public static void Derrotar(SerializedEnemy e) => Morrer(e);

        /// <summary>v277, modo de teste: o monstro cai pelas mãos de um herói, como num ataque: o dano que falta para zerar a vida
        /// conta para o herói (as proezas de ataque e de derrota andam), a vida vai a zero e a árvore de derrota do jogo corre
        /// com o herói no quadro dela (PlayerIndex), como no ataque do jogo. Devolve o nome do herói (null se não deu).</summary>
        public static string DerrotarPorHeroi(SerializedEnemy e, int indice)
        {
            if (e == null || string.IsNullOrEmpty(e.GUID) || e.Health <= 0) return null;
            if (_mortos.Contains(e.GUID)) { Log.Info("  «" + e.ModelId + "» já caiu; a derrota dele ainda corre"); return null; }
            var herois = Jogo.Partida?.ActivePlayers;
            if (herois == null || herois.Count == 0) return null;
            indice = ((indice % herois.Count) + herois.Count) % herois.Count;
            var heroi = herois[indice]; if (heroi == null) return null;
            string nome = NomeHeroi(heroi.Model?.Id);
            _mortos.Add(e.GUID);
            try
            {
                int dano = Math.Max(0, e.Health);
                var proezas = Jogo.Persistente?.FeatController;
                try { proezas?.ProgressEnemyAttacked(e, heroi, dano, 0, 0); } catch (Exception ex) { Log.Info("  proezas do ataque: " + ex.Message); }
                e.Health = 0; try { SingletonBehaviour<GameData>.Instance.SetDirty(); } catch { }
                try { proezas?.ProgressEnemyDefeated(e, heroi, false); } catch (Exception ex) { Log.Info("  proezas da derrota: " + ex.Message); }
                var gc = Jogo.Controle;
                var arvore = gc.GetEnemyDefeatedDT(e);
                if (arvore != null)
                {
                    arvore.blackboard.SetValue("EnemyGUID", e.GUID);
                    arvore.blackboard.SetValue("PlayerIndex", indice);
                    ((IProcess)arvore).Context = e;
                    Jogo.Persistente.ProcessStack.Schedule(arvore, arvore);
                }
                else gc.PerformManualEnemyDefeat(e);
                Log.Info("  caiu «" + e.ModelId + "» por " + nome + " (" + dano + " de dano)");
            }
            catch (Exception ex) { Log.Info("  não consegui dar por morto: " + ex.Message); }
            return nome;
        }

        // (um inimigo ja dado por morto, com a arvore de derrota ainda na fila, nao morre de novo: duas arvores para o mesmo
        // inimigo travaram a gravacao do fim de rodada no teste 10)
        static readonly HashSet<string> _mortos = new HashSet<string>();
        static void Morrer(SerializedEnemy e)
        {
            if (e == null || string.IsNullOrEmpty(e.GUID)) return;
            if (!_mortos.Add(e.GUID)) { Log.Info("  «" + e.ModelId + "» já caiu; a derrota dele ainda corre"); return; }
            try
            {
                var gc = Jogo.Controle;
                var arvore = gc.GetEnemyDefeatedDT(e);
                if (arvore != null)
                {
                    arvore.blackboard.SetValue("EnemyGUID", e.GUID);
                    ((IProcess)arvore).Context = e;
                    Jogo.Persistente.ProcessStack.Schedule(arvore, arvore);
                }
                else gc.PerformManualEnemyDefeat(e);
                Log.Info("  caiu «" + e.ModelId + "»");
            }
            catch (Exception ex) { Log.Info("  não consegui dar por morto: " + ex.Message); }
        }

        static void Estado(SerializedEnemy e, string estado, bool valor)
        {
            if (string.IsNullOrEmpty(estado)) return;
            if (!Enum.TryParse<SerializedEnemy.BoolFields>("Is" + estado, true, out var campo) && !Enum.TryParse(estado, true, out campo)) { Log.Info("  estado desconhecido: " + estado); return; }
            SerializedEnemy.SetBoolField(e, campo, valor);
        }

        static IEnumerable<Vector3> CasasDe(Dictionary<string, object> p)
        {
            var area = P.Area(p);
            if (area == null) yield break;
            for (int x = area[0]; x <= area[2]; x++)
                for (int y = area[1]; y <= area[3]; y++)
                    yield return Jogo.Mundo(x, y);
        }

        static IEnumerable<Transform> TransformsDe(Dictionary<string, object> p)
        {
            var cena = Jogo.Cena;
            var area = P.Area(p);
            if (cena?.AllGameGridCoords == null || area == null) yield break;
            foreach (var c in cena.AllGameGridCoords.Values)
            {
                if (c == null || c.OutOfBounds) continue;
                int x = Mathf.RoundToInt(c.transform.position.x), y = -Mathf.RoundToInt(c.transform.position.z);
                if (x >= area[0] && x <= area[2] && y >= area[1] && y <= area[3]) yield return c.transform;
            }
        }

        static readonly List<Transform> _destinos = new List<Transform>();

        /// <summary>Destaca casas ate a proxima rodada (ou o proximo "mover herois").</summary>
        public static int Destacar(IEnumerable<Transform> casas)
        {
            var cena = Jogo.Cena; if (cena == null || casas == null) return 0;
            int n = 0;
            foreach (var tr in casas) { if (tr == null || _destinos.Contains(tr)) continue; try { cena.AddPersistentHighlight(tr); _destinos.Add(tr); n++; } catch { } }
            return n;
        }

        /// <summary>Apaga o destaque das casas de destino do ultimo "mover herois".</summary>
        public static void LimparDestinos()
        {
            if (_destinos.Count == 0) return;
            var cena = Jogo.Cena;
            foreach (var tr in _destinos) { try { if (tr != null) cena?.RemovePersitentHighlight(tr); } catch { } }
            _destinos.Clear();
        }

        /// <summary>Apaga os destaques que valiam ate a proxima rodada.</summary>
        public static void LimparAteARodada()
        {
            var cena = Jogo.Cena;
            foreach (var tr in _ateARodada) { try { if (tr != null) cena?.RemovePersitentHighlight(tr); } catch { } }
            _ateARodada.Clear();
        }

        // ------------------------------------------------------------ v265: a partida em andamento
        static List<float[]> Posicoes(List<Transform> l) => l.Where(t => t != null).Select(t => new[] { t.position.x, t.position.y, t.position.z }).ToList();
        /// <summary>As casas que o mod destacou (as tres listas), pela posicao no mundo.</summary>
        public static EstadoDoMapa.RealcesE ExportarDestaques() => new EstadoDoMapa.RealcesE { Realces = Posicoes(_realces), AteARodada = Posicoes(_ateARodada), Destinos = Posicoes(_destinos) };

        /// <summary>A partida retomada: o jogo repoe os destaques gravados, mas o mod nao saberia apaga-los (os de ate a proxima
        /// rodada ficariam para sempre). Eles saem; os do mod voltam pelas listas dele (RestaurarDestaques).</summary>
        public static void EsquecerDestaquesDoJogo()
        {
            var cena = Jogo.Cena; if (cena == null) return;
            _realces.Clear(); _ateARodada.Clear(); _destinos.Clear();
            var m = cena.GetType().GetMethod("ClearAllHighlights", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public);
            if (m != null) m.Invoke(cena, null); else cena.HighlightsCoordinates.Clear();
        }

        public static void RestaurarDestaques(EstadoDoMapa.RealcesE e)
        {
            var cena = Jogo.Cena; if (cena == null || e == null) return;
            int n = 0;
            void Pos(List<float[]> de, List<Transform> para)
            {
                foreach (var p in de ?? new List<float[]>())
                {
                    if (p == null || p.Length < 3) continue;
                    var tr = Jogo.CasaDaGrade(new Vector3(p[0], p[1], p[2])); if (tr == null || para.Contains(tr)) continue;
                    try { cena.AddPersistentHighlight(tr); para.Add(tr); n++; } catch { }
                }
            }
            Pos(e.Realces, _realces); Pos(e.AteARodada, _ateARodada); Pos(e.Destinos, _destinos);
            if (n > 0) Log.Info("destaques como estavam: " + n + " casa(s)");
        }

        public static void LimparRealces()
        {
            LimparAteARodada();
            var cena = Jogo.Cena;
            foreach (var tr in _realces) { try { if (tr != null) cena?.RemovePersitentHighlight(tr); } catch { } }
            _realces.Clear();
        }
    }
}
