using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FFG.Core;
using FFG.D3;
using UnityEngine;
using static Bigorna.Idioma;

namespace Bigorna.Encontro
{
    /// <summary>
    /// "Continuar herois": o grupo de uma partida gravada do jogo (um save) entra num mapa avulso ou numa campanha do Bigorna
    /// como esta: herois (armas montadas, apetrecho, virtudes), itens, ouro, XP, materiais, receitas, armas compartilhadas,
    /// pericias, lendas e companheiros liberados, proezas (em andamento e concluidas) e as fraquezas dos monstros ja
    /// descobertas. O inventario inicial que o autor definiu fica de fora (ele vem com "Grupo novo").
    /// O save escolhido nao muda ao comecar. No fim do mapa (ou da campanha), a mesa escolhe: levar o grupo de volta ao save,
    /// criar um save novo com ele, ou descartar.
    /// </summary>
    public static class GrupoDoSave
    {
        /// <summary>Uma partida gravada do jogo, para a lista de escolha.</summary>
        public class Save
        {
            public int Slot; public string Nome; public string Guid; public Act Ato; public DateTime Quando; public bool NoMeioDeMissao;
            /// <summary>A campanha da comunidade de onde e a partida (null: campanha do jogo).</summary>
            public string Campanha;
            /// <summary>O carimbo de tempo da gravacao de onde o grupo saiu (0: desconhecido).</summary>
            public long Carimbo;
            public string Rotulo => (string.IsNullOrEmpty(Nome) ? T("(sem nome)", "(no name)") : Nome);
            public string Detalhe => T("Ato ", "Act ") + (Ato == Act.ActII ? "II" : Ato == Act.ActIII ? "III" : "I") + " · " + T("ranhura ", "slot ") + Slot
                + (Quando == DateTime.MinValue ? "" : " · " + DataHora(Quando)) + (NoMeioDeMissao ? T(" · no meio de uma missão", " · in the middle of a quest") : "")
                + (Campanha != null ? T(" · campanha da comunidade «", " · community campaign “") + Campanha + T("»", "”") : "");
        }

        /// <summary>De onde veio o grupo em jogo agora (null: grupo novo).</summary>
        public static Save Origem { get; private set; }

        /// <summary>O grupo no fim do mapa (o jogo em JSON), esperando a escolha da mesa.</summary>
        static string _fim;
        static Save _fimOrigem;
        static string _fimNome;
        static string _aviso;
        /// <summary>v301: o que o grupo ganhou na aventura (os nomes, feitos no fim do mapa, quando o conteúdo dele ainda está
        /// registrado) e, disso, o que fica bloqueado na volta (o conteúdo próprio do mapa: itens, armas, receitas, perícias e
        /// proezas B_/BIGORNA_ que a partida de origem não conhece).</summary>
        static List<string> _ganhos = new List<string>(), _bloqueados = new List<string>();
        public static bool Pendente => _fim != null;

        /// <summary>O texto que explica a diferenca entre os dois botoes (a ficha e a lista de saves mostram).</summary>
        public static string TextoDosBotoes => T("«Grupo novo» começa com o inventário inicial definido pelo criador. «Usar meus heróis» traz o grupo de uma partida gravada como ele está (heróis, armas, itens, ouro, XP, materiais, receitas, perícias, proezas e as fraquezas já descobertas dos monstros), sem o inventário inicial do criador; a partida gravada escolhida não muda, e no fim vocês escolhem se o grupo volta para ela, vira uma partida gravada nova ou é descartado.",
            "“New party” starts with the starting inventory set by the creator. “Use my heroes” brings the party of a saved game as it is (heroes, weapons, items, gold, XP, materials, recipes, skills, feats and the monster weaknesses already discovered), without the creator's starting inventory; the chosen save does not change, and at the end you choose whether the party goes back to it, becomes a new save or is discarded.");

        public static string TextoCurto => T("«Grupo novo» traz o inventário inicial definido pelo criador. «Usar meus heróis» traz o grupo de uma partida gravada como ele está, sem esse inventário.",
            "“New party” brings the starting inventory set by the creator. “Use my heroes” brings the party of a saved game as it is, without that inventory.");

        static SaveLoadController Salvar => SingletonBehaviour<SaveLoadController>.IsInitialized ? SingletonBehaviour<SaveLoadController>.Instance : null;

        /// <summary>As partidas gravadas, a mais recente primeiro (fora a ranhura de rascunho dos mapas avulsos do Bigorna).</summary>
        public static List<Save> Saves()
        {
            var r = new List<Save>(); if (Salvar == null) return r;
            foreach (var kv in Bigorna.Campanha.SavesDaComunidade.Infos())
            {
                var i = kv.Value; if (i == null || kv.Key < 1) continue;
                if (kv.Key == 0 && (i.PartyName == "Bigorna" || i.PartyName == Lancador.NomeDoOneshot)) continue;   // (o rascunho que os mapas avulsos usam: refeito a cada mapa)
                DateTime quando = DateTime.MinValue; try { if (i.Timestamp > 0) quando = new DateTime(i.Timestamp); } catch { }
                r.Add(new Save { Slot = kv.Key, Nome = i.PartyName, Guid = i.SlotGUID, Ato = i.Act, Quando = quando, Campanha = Bigorna.Campanha.SavesDaComunidade.CampanhaDe(i) });
            }
            return r.OrderByDescending(x => x.Quando).ToList();
        }

        /// <summary>O jogo gravado mais recente de uma ranhura (a partida inteira).</summary>
        static SerializedSaveData Ler(int slot)
        {
            var s = Salvar; if (s == null) return null;
            try { return s.GetMostRecentSaveData(slot); } catch (Exception ex) { Log.Erro("lendo o save " + slot, ex); return null; }
        }

        /// <summary>A partida (o estado do jogo) da gravacao mais recente de uma ranhura, ou null.</summary>
        public static SerializedGame JogoDoSave(int slot) => Ler(slot)?.GameSceneData?.GameState;
        /// <summary>v271: a gravação inteira mais recente de uma ranhura (o quadro "O que vai com a equipe").</summary>
        public static SerializedSaveData DadosDoSave(int slot) => Ler(slot);

        /// <summary>v262, Novo jogo +: o grupo de uma partida oficial passa a outra partida oficial (o que so existe nos mapas
        /// do Bigorna fica de fora, como na volta ao save).</summary>
        public static void CopiarParaNovoJogo(SerializedGame de, SerializedGame para) => Copiar(de, para, false);

        /// <summary>Uma partida nova (de mapa ou de campanha) recebe o grupo do save. Devolve um erro, ou null.</summary>
        public static string Trazer(SerializedGame partida, Save save)
        {
            Origem = null;
            if (save == null) return null;
            var dados = Ler(save.Slot); var g = dados?.GameSceneData?.GameState;
            if (g == null) return T("Não consegui ler a partida gravada «", "Could not read the saved game “") + save.Rotulo + T("».", "”.");
            Copiar(g, partida, true);
            Origem = save; Origem.Guid = dados.SlotGUID ?? save.Guid; Origem.Carimbo = dados.Timestamp;
            Log.Info("grupo do save " + save.Slot + " («" + save.Nome + "»): " + partida.Gold + " de ouro, " + (partida.ItemInventory?.Count ?? 0) + " itens, " + (partida.UnlockedSkills?.Count ?? 0) + " perícias, "
                + (partida.RealCompletedFeats?.Count ?? 0) + " proezas concluídas, " + (partida.DiscoveredEnemyVulnerabilities?.Count ?? 0) + " fraquezas descobertas");
            return null;
        }

        /// <summary>Uma campanha reaberta pelo menu do jogo: o grupo dela veio deste save (nada e copiado de novo).</summary>
        public static void Lembrar(Save s) { Origem = s; }

        /// <summary>Grupo novo: nada vem de save nenhum.</summary>
        public static void SemOrigem() { Origem = null; }

        /// <summary>v265: a partida de origem da equipe em jogo, para a partida em andamento (null: equipe nova).</summary>
        public static Formato.EstadoDoMapa.OrigemE ExportarOrigem() => Origem == null ? null : new Formato.EstadoDoMapa.OrigemE
        {
            Slot = Origem.Slot, Nome = Origem.Nome, Guid = Origem.Guid, Ato = (int)Origem.Ato, Quando = Origem.Quando == DateTime.MinValue ? 0 : Origem.Quando.Ticks,
            NoMeio = Origem.NoMeioDeMissao, Campanha = Origem.Campanha, Carimbo = Origem.Carimbo
        };

        /// <summary>v265: a partida retomada lembra de onde veio a equipe (para a escolha do fim do mapa).</summary>
        public static void ImportarOrigem(Formato.EstadoDoMapa.OrigemE o)
        {
            if (o == null) { Origem = null; return; }
            DateTime quando = DateTime.MinValue; try { if (o.Quando > 0) quando = new DateTime(o.Quando); } catch { }
            Origem = new Save { Slot = o.Slot, Nome = o.Nome, Guid = o.Guid, Ato = (Act)o.Ato, Quando = quando, NoMeioDeMissao = o.NoMeio, Campanha = o.Campanha, Carimbo = o.Carimbo };
        }

        /// <summary>O que e do grupo passa de uma partida a outra; o resto (missao, mapa-mundi, cidade, historia) fica.
        /// As listas sao copiadas dentro das listas de destino (o controle de proezas do jogo guarda as dele).</summary>
        static void Copiar(SerializedGame de, SerializedGame para, bool novoMapa)
        {
            // (o conteúdo próprio de um mapa ou campanha do Bigorna (itens, receitas, perícias, proezas e peças da Oficina: B_...,
            //  BIGORNA_...) nunca passa de uma obra a outra: na volta à partida de origem, ele fica no mapa; v304: na ida para um mapa
            //  novo também (antes ia, e um item próprio de outra campanha, desconhecido no mapa novo, derrubava o jogo no espólio de
            //  um monstro: NullReference em SerializedGame.GetDiscoveredItem, visto num mapa oneshot com o grupo da «Teste do Canal»).
            //  Na volta, o conteúdo próprio que a partida de destino já tinha (de uma campanha da comunidade) fica com ela)
            bool Fica(string id) => !Proprio(id);
            bool Dela(string id) => !novoMapa && Proprio(id);
            para.Gold = de.Gold; para.PartyXP = de.PartyXP;
            para.FeatRerollsRemaining = de.FeatRerollsRemaining; para.TotalFeatsRerolled = de.TotalFeatsRerolled;
            Lista(de.CraftingMaterials, ref para.CraftingMaterials, x => x != null && Fica(x.Id), x => x != null && Dela(x.Id));
            Lista(de.ItemInventory, ref para.ItemInventory, x => x != null && Fica(x.Id), x => x != null && Dela(x.Id));
            Lista(de.DiscoveredRecipes, ref para.DiscoveredRecipes, x => x != null && Fica(x.Id), x => x != null && Dela(x.Id));
            Lista(de.SharedWeaponIds, ref para.SharedWeaponIds, Fica, Dela);
            Lista(de.DiscoveredEnemyVulnerabilities, ref para.DiscoveredEnemyVulnerabilities, null);
            Lista(de.UnlockedSkills, ref para.UnlockedSkills, Fica, Dela);
            Lista(de.UnlockedLegends, ref para.UnlockedLegends, Fica, Dela);
            Lista(de.UnlockedCompanions, ref para.UnlockedCompanions, Fica, Dela);
            Lista(de.FeatProgresses, ref para.FeatProgresses, x => Fica(x.RealFeatId), x => Dela(x.RealFeatId));
            Lista(de.RealCompletedFeats, ref para.RealCompletedFeats, Fica, Dela);
            Lista(de.PendingNewFeatIds, ref para.PendingNewFeatIds, Fica, Dela);
            if (de.AllPlayers == null || para.AllPlayers == null) return;
            foreach (var h in de.AllPlayers)
            {
                if (h == null || string.IsNullOrEmpty(h.HeroId)) continue;
                var alvo = para.AllPlayers.FirstOrDefault(x => x != null && x.HeroId == h.HeroId);
                if (alvo == null) continue;
                int indice = alvo.Index; var saude = alvo.HealthState; int bonus = alvo.DamageBonus;
                // (armas ou apetrecho da Oficina num heroi que volta: ele fica com os que tinha na partida)
                var armas = alvo.EquippedWeapons; var padrao = alvo.DefaultWeaponsBuild; var apetrecho = alvo.EquippedTrinketId; int mao = alvo.EquippedWeaponIndex;
                bool proprias = ((h.EquippedWeapons ?? new List<SerializedWeapon>()).Concat(h.DefaultWeaponsBuild ?? new List<SerializedWeapon>())
                    .Any(w => w != null && (Proprio(w.Id) || Proprio(w.PartAId) || Proprio(w.PartBId) || Proprio(w.PartCId))) || Proprio(h.EquippedTrinketId));
                try { JsonUtility.FromJsonOverwrite(JsonUtility.ToJson(h), alvo); } catch (Exception ex) { Log.Info("  herói " + h.HeroId + ": " + ex.Message); continue; }
                alvo.Index = indice;
                if (proprias) { alvo.EquippedWeapons = armas; alvo.DefaultWeaponsBuild = padrao; alvo.EquippedTrinketId = apetrecho; alvo.EquippedWeaponIndex = mao; Log.Info("  " + h.HeroId + ": armas da Oficina ficam no mapa"); }
                if (novoMapa) { alvo.HealthState = HeroHealth.Normal; alvo.DamageBonus = 0; }   // (um mapa novo comeca com todos inteiros, como uma missao do jogo)
                // (v386: na volta, os ferimentos do mapa ficam nele: a partida de origem guarda os dela. O jogo só cura quem estava no
                //  grupo da missão anterior, e um herói ferido ou derrotado num mapa do Bigorna entrava assim na missão oficial seguinte)
                else { alvo.HealthState = saude; alvo.DamageBonus = bonus; }
            }
        }

        /// <summary>Um id do que o mapa criou (Oficina): itens, receitas, proezas B_..., pericias e runas BIGORNA_...</summary>
        static bool Proprio(string id) => !string.IsNullOrEmpty(id) && (id.StartsWith("B_", StringComparison.Ordinal) || id.StartsWith("BIGORNA_", StringComparison.Ordinal));

        /// <summary>v301: o que o grupo tem no fim e não tinha na partida de origem (ouro, XP, itens, armas, materiais, receitas,
        /// perícias e proezas), com os nomes; e, disso, o que é conteúdo próprio do mapa (fica bloqueado na volta).</summary>
        static void Ganhos(SerializedGame antes, SerializedGame depois, out List<string> ganhos, out List<string> bloqueados)
        {
            ganhos = new List<string>(); bloqueados = new List<string>();
            if (depois == null) return;
            var g = ganhos; var b = bloqueados;
            int ouro = depois.Gold - (antes?.Gold ?? 0), xp = depois.PartyXP - (antes?.PartyXP ?? 0);
            if (ouro > 0) g.Add(ouro + T(" de ouro", " gold")); if (xp > 0) g.Add(xp + " XP");
            // (uma lista de ids: o que sobra de "depois" tirados os de "antes", um a um, com o nome e a conta)
            void Novos(IEnumerable<string> de, IEnumerable<string> base0, Func<string, string> nome, string tipo)
            {
                var resto = (base0 ?? Enumerable.Empty<string>()).Where(x => x != null).GroupBy(x => x).ToDictionary(x => x.Key, x => x.Count());
                var novos = new List<string>();
                foreach (var id in (de ?? Enumerable.Empty<string>()).Where(x => !string.IsNullOrEmpty(x))) { if (resto.TryGetValue(id, out var n) && n > 0) resto[id] = n - 1; else novos.Add(id); }
                foreach (var grupo in novos.GroupBy(x => x))
                {
                    var rotulo = nome(grupo.Key) + (tipo != null ? " (" + tipo + ")" : "") + (grupo.Count() > 1 ? " ×" + grupo.Count() : "");
                    g.Add(rotulo); if (Proprio(grupo.Key)) b.Add(rotulo);
                }
            }
            string NomeItem(string id) { try { var m = UserCollectionManager.GetItem(id, false); if (m != null) { var t = FFGLocalization.Get(m.KeyName, false); if (!string.IsNullOrEmpty(t) && t != m.KeyName) return Limpo(t); } } catch { } return id; }
            string NomeArma(string id) { try { var m = UserCollectionManager.GetWeapon(id, false); if (m != null) { var t = FFGLocalization.Get(m.KeyName, false); if (!string.IsNullOrEmpty(t) && t != m.KeyName) return Limpo(t); } } catch { } return id; }
            Novos(depois.ItemInventory?.Where(x => x != null).Select(x => x.Id), antes?.ItemInventory?.Where(x => x != null).Select(x => x.Id), NomeItem, null);
            Novos(depois.SharedWeaponIds, antes?.SharedWeaponIds, NomeArma, T("arma", "weapon"));
            // (v333: a receita leva o nome do que ela cria: item, arma ou peça de arma; antes saía o id, «RECIPE_WEAPON_PART_B_WAND_1»)
            string NomeReceita(string id)
            {
                try
                {
                    var r = UserCollectionManager.GetRecipe(id, false); if (r == null) return id;
                    var c = Bigorna.Dados.Serial.Modelo(r)["CraftedItemId"]; var alvo = c is Newtonsoft.Json.Linq.JObject ? Bigorna.Dados.Serial.IdDe(c) : (string)c;
                    if (string.IsNullOrEmpty(alvo)) return id;
                    string De(UnityEngine.Object m, string k) { if (m == null || string.IsNullOrEmpty(k)) return null; var t = FFGLocalization.Get(k, false); return !string.IsNullOrEmpty(t) && t != k ? Limpo(t) : null; }
                    var it = UserCollectionManager.GetItem(alvo, false); var n = De(it, it?.KeyName);
                    if (n == null) { var w = UserCollectionManager.GetWeapon(alvo, false); n = De(w, w?.KeyName); }
                    if (n == null) { var p = UserCollectionManager.GetWeaponPart(alvo, false); n = De(p, p?.KeyName); }
                    return n ?? id;
                }
                catch { return id; }
            }
            Novos(depois.DiscoveredRecipes?.Where(x => x != null).Select(x => x.Id), antes?.DiscoveredRecipes?.Where(x => x != null).Select(x => x.Id), NomeReceita, T("receita", "recipe"));
            Novos(depois.UnlockedSkills, antes?.UnlockedSkills, id => id, T("perícia", "skill"));
            Novos(depois.RealCompletedFeats, antes?.RealCompletedFeats, id => id, T("proeza", "feat"));
            // os materiais: a diferença de quantidade
            var tinha = (antes?.CraftingMaterials ?? new List<SerializedCraftingMaterial>()).Where(x => x != null && x.Id != null).GroupBy(x => x.Id).ToDictionary(x => x.Key, x => x.Sum(y => y.Qty));
            foreach (var m in (depois.CraftingMaterials ?? new List<SerializedCraftingMaterial>()).Where(x => x != null && x.Id != null).GroupBy(x => x.Id))
            {
                int n = m.Sum(y => y.Qty) - (tinha.TryGetValue(m.Key, out var a) ? a : 0); if (n <= 0) continue;
                string nome = m.Key; try { var mm = UserCollectionManager.GetCraftingMaterial(m.Key, false); if (mm != null) { var t = FFGLocalization.Get(mm.KeyName, false); if (!string.IsNullOrEmpty(t) && t != mm.KeyName) nome = Limpo(t); } } catch { }
                // (v333: em português o jogo chama os materiais «de Minerais», «de Metal»: o «de» sai)
                var semDe = System.Text.RegularExpressions.Regex.Replace(nome, "^(de|do|da|dos|das) ", ""); if (semDe.Length > 0 && semDe != nome) nome = char.ToUpper(semDe[0]) + semDe.Substring(1);
                var rotulo = nome + " ×" + n; g.Add(rotulo); if (Proprio(m.Key)) b.Add(rotulo);
            }
        }
        static string Limpo(string t) => System.Text.RegularExpressions.Regex.Replace(t ?? "", "<[^>]+>", "").Trim();

        static void Lista<T>(List<T> de, ref List<T> para, Func<T, bool> fica, Func<T, bool> guardar = null)
        {
            if (para == null) para = new List<T>();
            var dela = guardar == null ? new List<T>() : para.Where(guardar).ToList();   // (v304: o que a partida de destino já tinha e fica)
            para.Clear();
            if (de != null) para.AddRange(fica == null ? de : de.Where(fica));
            para.AddRange(dela);
        }

        /// <summary>v304: a rede de segurança no começo de um mapa: um item do inventário (ou o apetrecho de um herói) que o jogo não
        /// conhece agora sai, com um aviso no registro. O jogo quebrava nele no espólio de um monstro (GetDiscoveredItem) e na loja.</summary>
        public static int TirarDesconhecidos(SerializedGame g)
        {
            if (g == null) return 0;
            int n = 0;
            // (o jogo acha o modelo do item só entre os da coleção (ownedOnly), ao ler a partida: um item registrado depois ganha o
            //  modelo de novo aqui; o que continua sem modelo sai)
            bool Conhece(string id) { try { return !string.IsNullOrEmpty(id) && UserCollectionManager.GetItem(id, true) != null; } catch { return false; } }
            if (g.ItemInventory != null)
                foreach (var x in g.ItemInventory.ToList())
                {
                    if (x != null && x.Model == null && x.Id != null) { try { x.OnAfterDeserialize(); } catch { } }
                    if (x == null || x.Model == null) { g.ItemInventory.Remove(x); n++; Log.Info("  item desconhecido tirado do inventário: " + (x?.Id ?? "(vazio)")); }
                }
            foreach (var h in g.AllPlayers ?? new SerializedPlayer[0])
                if (h != null && !string.IsNullOrEmpty(h.EquippedTrinketId) && !Conhece(h.EquippedTrinketId)) { Log.Info("  apetrecho desconhecido tirado de " + h.HeroId + ": " + h.EquippedTrinketId); h.EquippedTrinketId = null; n++; }
            return n;
        }

        // ------------------------------------------------------------ o fim
        /// <summary>O mapa (ou a campanha) terminou: o grupo como esta agora espera a escolha da mesa.</summary>
        public static void AoTerminar(string nome)
        {
            if (Origem == null) return;
            try
            {
                var d = Jogo.DadosJogo?.Data; if (d == null) return;
                _fim = JsonUtility.ToJson(d); _fimOrigem = Origem; _fimNome = nome; _aviso = null; Reserva = false;
                _situacao = Verificar(_fimOrigem);
                try { Ganhos(Ler(_fimOrigem.Slot)?.GameSceneData?.GameState, d, out _ganhos, out _bloqueados); } catch (Exception ex) { _ganhos = new List<string>(); _bloqueados = new List<string>(); Log.Erro("o que o grupo ganhou", ex); }
                if (_ganhos.Count > 0) Log.Info("  ganhos da aventura: " + string.Join(" · ", _ganhos.ToArray()) + (_bloqueados.Count > 0 ? " (bloqueados: " + string.Join(" · ", _bloqueados.ToArray()) + ")" : ""));
                GuardarPendente();
                Log.Info("partida de origem «" + _fimOrigem.Nome + "»: " + (_situacao == Situacao.Igual ? "como estava" : _situacao == Situacao.Mudou ? "mudou durante a aventura" : "não está mais lá"));
                Log.Info("fim de «" + nome + "» com o grupo do save " + Origem.Slot + ": a mesa escolhe o destino do grupo");
            }
            catch (Exception ex) { Log.Erro("guardando o grupo no fim", ex); }
            Origem = null;
        }

        // ------------------------------------------------------------ a partida de origem, no fim
        enum Situacao { Igual, Mudou, Sumiu }
        static Situacao _situacao;
        static DateTime _mudouEm;

        /// <summary>A partida de onde o grupo saiu, agora: a mesma gravacao (o grupo pode voltar a ela), outra gravacao (ela foi
        /// jogada ou gravada de novo durante a aventura) ou nenhuma (apagada, ou a ranhura guarda outra partida). Se a partida
        /// mudou de ranhura, a ranhura nova passa a valer.</summary>
        static Situacao Verificar(Save o)
        {
            _mudouEm = DateTime.MinValue;
            var dados = Ler(o.Slot);
            if (dados == null || (!string.IsNullOrEmpty(o.Guid) && dados.SlotGUID != o.Guid))
            {
                dados = null;
                if (!string.IsNullOrEmpty(o.Guid)) foreach (var kv in Bigorna.Campanha.SavesDaComunidade.Infos()) if (kv.Value?.SlotGUID == o.Guid) { o.Slot = kv.Key; dados = Ler(kv.Key); break; }
                if (dados == null) return Situacao.Sumiu;
                Log.Info("a partida de origem «" + o.Nome + "» está agora na ranhura " + o.Slot);
            }
            if (o.Carimbo != 0 && dados.Timestamp == o.Carimbo) return Situacao.Igual;
            try { if (dados.Timestamp > 0) _mudouEm = new DateTime(dados.Timestamp); } catch { }
            return Situacao.Mudou;
        }

        static string LevarAoSave()
        {
            var o = _fimOrigem;
            if (Verificar(o) != Situacao.Igual) { _situacao = Verificar(o); return T("A partida oficial mudou agora há pouco: o grupo não foi levado.", "The official game changed just now: the party was not taken there."); }
            var dados = Ler(o.Slot); var g = dados?.GameSceneData?.GameState;
            if (g == null) return T("A partida gravada «", "The saved game “") + o.Rotulo + T("» não está mais lá.", "” is no longer there.");
            var fim = JsonUtility.FromJson<SerializedGame>(_fim);
            Copiar(fim, g, false);
            Gravar(dados, o.Slot);
            return null;
        }

        static string NovoSave()
        {
            var o = _fimOrigem;
            if (Verificar(o) == Situacao.Sumiu) { _situacao = Situacao.Sumiu; return T("A partida gravada «", "The saved game “") + o.Rotulo + T("» não está mais lá.", "” is no longer there."); }
            var dados = Ler(o.Slot); var g = dados?.GameSceneData?.GameState;
            if (g == null) return T("A partida gravada «", "The saved game “") + o.Rotulo + T("» não está mais lá.", "” is no longer there.");
            var fim = JsonUtility.FromJson<SerializedGame>(_fim);
            Copiar(fim, g, false);
            int slot; try { slot = Salvar.GetFirstFreeIndex(); } catch (Exception ex) { return ex.Message; }
            var guid = System.Guid.NewGuid().ToString("N");
            dados.SlotGUID = guid; g.SaveSlotGUID = guid;
            dados.PartyName = g.PartyName = (o.Nome ?? "") + " · " + (_fimNome ?? "Bigorna");
            Gravar(dados, slot);
            return null;
        }

        /// <summary>Um arquivo novo na ranhura, como o jogo grava (o mais recente vale; os antigos ficam como historico).</summary>
        static void Gravar(SerializedSaveData dados, int slot)
        {
            var agora = DateTime.Now;
            dados.Timestamp = agora.Ticks;
            var g = dados.GameSceneData?.GameState;
            if (g != null) { dados.AllPlayers = g.AllPlayers; dados.ProductIDs = g.OwnedProductIDs ?? dados.ProductIDs; }
            var caminho = Path.Combine(SaveLoadController.GetSaveDirectory(slot), agora.ToString("yyyy-MM-dd_HH-mm-ss") + ".sav");
            IOUtility.WriteJsonToFile(dados, caminho, true, false);
            Log.Info("grupo gravado na ranhura " + slot + ": " + caminho);
        }

        // ------------------------------------------------------------ a janela da escolha (no menu, ou no mapa-mundi ao fim de uma campanha)
        static GUIStyle _titulo, _texto, _botao, _janela;
        /// <summary>v286: com o quadro «O que fazer com o grupo?» na tela, a interface do jogo por baixo não recebe cliques (o
        /// quadro é desenhado pelo mod, por cima dela: um clique nele também caía no botão do menu embaixo, e abria os Mapas da
        /// comunidade). O sistema de eventos do jogo fica desligado enquanto o quadro está aberto.</summary>
        static UnityEngine.EventSystems.EventSystem _eventosDesligados;
        public static void Batimento()
        {
            var cena = Jogo.CenaAtual();
            bool aberto = _fim != null && (Reserva || cena != Scene.Titlescene) && !NoQuadroDoJogo && cena != Scene.Game && !(Jogo.Carregador != null && Jogo.Carregador.IsLoading);
            if (aberto && _eventosDesligados == null)
            {
                var es = UnityEngine.EventSystems.EventSystem.current;
                if (es != null && es.enabled) { es.enabled = false; _eventosDesligados = es; }
            }
            else if (!aberto && _eventosDesligados != null) { try { _eventosDesligados.enabled = true; } catch { } _eventosDesligados = null; }
        }
        // ------------------------------------------------ v287: a pergunta no quadro do próprio jogo (TelaDeMapas.PerguntarGrupo)
        /// <summary>A pergunta está no quadro do jogo: o desenho do mod (o reserva) fica de lado.</summary>
        public static bool NoQuadroDoJogo;
        /// <summary>v334: o quadro do mod (IMGUI) só aparece quando o quadro do jogo não abriu: antes, ele piscava na tela no
        /// segundo e meio até o quadro do jogo aparecer.</summary>
        public static bool Reserva;
        public class Opcao { public string Rotulo; public Func<string> Fazer; }
        public static string TituloDoFim => T("O que fazer com o grupo?", "What to do with the party?");
        public static List<string> TextosDoFim()
        {
            var r = new List<string>(); if (_fim == null) return r;
            r.Add(T("«", "“") + (_fimNome ?? "") + T("» terminou. O grupo veio da partida gravada «", "” is over. The party came from the saved game “") + _fimOrigem.Rotulo + T("» (", "” (") + _fimOrigem.Detalhe + ").");
            if (_situacao == Situacao.Mudou)
                r.Add(T("A partida «", "The game “") + _fimOrigem.Rotulo + T("» mudou depois que o grupo saiu dela", "” changed after the party left it") + (_mudouEm == DateTime.MinValue ? "" : T(" (gravada em ", " (saved on ") + DataHora(_mudouEm) + ")")
                    + T(". O butim desta aventura fica fora dela: o grupo voltaria por cima do que aconteceu lá nesse meio-tempo, e isso se perderia. Vocês podem gravar uma cópia da partida, como ela está agora, com o grupo desta aventura; a original fica como está.",
                        ". This adventure's loot stays out of it: the party would go back over what happened there in the meantime, and that would be lost. You can create a copy of that game, as it is now, with this adventure's party; the original stays as it is."));
            else if (_situacao == Situacao.Sumiu)
                r.Add(T("A partida «", "The game “") + _fimOrigem.Rotulo + T("» foi apagada (ou a ranhura dela guarda outra partida). O grupo desta aventura só pode ser descartado.", "” was deleted (or its slot holds another game). This adventure's party can only be discarded."));
            if (_ganhos.Count > 0) r.Add(T("Nesta aventura o grupo ganhou: ", "In this adventure the party gained: ") + string.Join(" · ", _ganhos.ToArray()) + ".");
            if (_bloqueados.Count > 0 && _situacao != Situacao.Sumiu)
                r.Add("<color=#ffd27a>" + (_fimOrigem.Campanha == null
                    ? T("Ficam bloqueados, para não levar à campanha oficial conteúdo que o jogo não conhece: ", "Blocked, so that content the game does not know never reaches the official campaign: ")
                    : T("Ficam bloqueados, porque a campanha «", "Blocked, because the campaign “") + _fimOrigem.Campanha + T("» não conhece o conteúdo deste mapa: ", "” does not know this map's content: "))
                    + string.Join(" · ", _bloqueados.ToArray()) + T(". O resto vai com o grupo.", ". The rest goes with the party.") + "</color>");
            if (_aviso != null) r.Add("<color=#ff9a7a>" + _aviso + "</color>");
            return r;
        }
        /// <summary>As escolhas do fim; cada uma devolve o erro (e o quadro fica, com o erro) ou null (e a pergunta acaba).</summary>
        public static List<Opcao> OpcoesDoFim()
        {
            var r = new List<Opcao>(); if (_fim == null) return r;
            Func<string> acabou(Func<string> f) => () => { string erro; try { erro = f(); } catch (Exception ex) { Log.Erro("o destino do grupo", ex); erro = ex.Message; } if (erro != null) _aviso = erro; else Terminar(); return erro; };
            // (v333, pedido do Victor: as três respostas, nesta ordem)
            r.Add(new Opcao { Rotulo = T("Manter como está", "Keep it as it is"), Fazer = acabou(() => { Log.Info("grupo do fim descartado"); return null; }) });
            if (_situacao == Situacao.Igual) r.Add(new Opcao { Rotulo = T("Adicionar itens encontrados", "Add the items found"), Fazer = acabou(LevarAoSave) });
            if (_situacao != Situacao.Sumiu) r.Add(new Opcao { Rotulo = T("Salvar como novo grupo", "Save as a new party"), Fazer = acabou(NovoSave) });
            return r;
        }
        static void Terminar() { Reserva = false; _fim = null; _fimOrigem = null; _fimNome = null; _aviso = null; _ganhos = new List<string>(); _bloqueados = new List<string>(); NoQuadroDoJogo = false; ApagarPendente(); try { Menu.PainelMapas.Reler(); } catch { } }

        // ------------------------------------------------ v289: a pergunta guardada em disco
        /// <summary>v289: o grupo no fim do mapa fica também num arquivo até a mesa escolher: se o jogo fechar antes (queda,
        /// Alt+F4, falta de luz), a pergunta volta na próxima tela de título, e o butim da aventura não se perde.</summary>
        static string ArquivoPendente => Path.Combine(Application.persistentDataPath, "Bigorna", "GrupoPendente.json");
        class Pendencia { public string Fim, Nome; public Save Origem; public long Quando; public List<string> Ganhos, Bloqueados; }
        static void GuardarPendente()
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(ArquivoPendente));
                var tmp = ArquivoPendente + ".tmp";
                File.WriteAllText(tmp, Newtonsoft.Json.JsonConvert.SerializeObject(new Pendencia { Fim = _fim, Nome = _fimNome, Origem = _fimOrigem, Quando = DateTime.Now.Ticks, Ganhos = _ganhos, Bloqueados = _bloqueados }));
                if (File.Exists(ArquivoPendente)) File.Delete(ArquivoPendente);
                File.Move(tmp, ArquivoPendente);
            }
            catch (Exception ex) { Log.Erro("guardando a pergunta do grupo", ex); }
        }
        static void ApagarPendente() { try { if (File.Exists(ArquivoPendente)) File.Delete(ArquivoPendente); } catch (Exception ex) { Log.Erro("apagando a pergunta do grupo", ex); } }
        /// <summary>Na tela de título: uma pergunta que ficou sem resposta (o jogo fechou antes) volta.</summary>
        public static void RecuperarPendente()
        {
            if (_fim != null || !File.Exists(ArquivoPendente)) return;
            try
            {
                var p = Newtonsoft.Json.JsonConvert.DeserializeObject<Pendencia>(File.ReadAllText(ArquivoPendente));
                if (p == null || string.IsNullOrEmpty(p.Fim) || p.Origem == null) { ApagarPendente(); return; }
                _fim = p.Fim; _fimNome = p.Nome; _fimOrigem = p.Origem; _aviso = null; NoQuadroDoJogo = false; Reserva = false; _ganhos = p.Ganhos ?? new List<string>(); _bloqueados = p.Bloqueados ?? new List<string>();
                _situacao = Verificar(_fimOrigem);
                Log.Info("o destino do grupo de «" + (_fimNome ?? "") + "» ficou sem resposta da outra vez; a pergunta volta");
            }
            catch (Exception ex) { Log.Erro("lendo a pergunta do grupo", ex); }
        }

        public static void Desenhar()
        {
            if (_fim == null || NoQuadroDoJogo) return;
            var cena = Jogo.CenaAtual(); if (!Reserva && cena == Scene.Titlescene) return;   // (v334: na tela de título, o quadro do jogo vem primeiro)
            if (cena == Scene.Game || (Jogo.Carregador != null && Jogo.Carregador.IsLoading)) return;
            if (_botao == null)
            {
                _botao = new GUIStyle(GUI.skin.button) { fontSize = 16, padding = new RectOffset(12, 12, 8, 8), wordWrap = true };
                _titulo = new GUIStyle(GUI.skin.label) { fontSize = 20, fontStyle = FontStyle.Bold, wordWrap = true };
                _texto = new GUIStyle(GUI.skin.label) { fontSize = 15, wordWrap = true };
                _janela = new GUIStyle(GUI.skin.window);
            }
            float w = Mathf.Min(760f, Screen.width - 40f), h = _situacao == Situacao.Igual ? 330f : 380f;
            var r = new Rect((Screen.width - w) / 2f, (Screen.height - h) / 2f, w, h);
            GUI.Box(r, GUIContent.none, _janela); GUI.Box(r, GUIContent.none, _janela);   // (duas vezes: mais opaca)
            GUILayout.BeginArea(new Rect(r.x + 18f, r.y + 14f, r.width - 36f, r.height - 28f));
            GUILayout.Label(T("O que fazer com o grupo?", "What to do with the party?"), _titulo);
            GUILayout.Label(T("«", "“") + (_fimNome ?? "") + T("» terminou. O grupo veio da partida gravada «", "” is over. The party came from the saved game “") + _fimOrigem.Rotulo + T("» (", "” (") + _fimOrigem.Detalhe + ").", _texto);
            // (a partida de origem mudou durante a aventura: o butim fica fora dela, e a copia leva a partida como esta agora)
            if (_situacao == Situacao.Mudou)
                GUILayout.Label(T("A partida «", "The game “") + _fimOrigem.Rotulo + T("» mudou depois que o grupo saiu dela", "” changed after the party left it") + (_mudouEm == DateTime.MinValue ? "" : T(" (gravada em ", " (saved on ") + DataHora(_mudouEm) + ")")
                    + T(". O butim desta aventura fica fora dela: o grupo voltaria por cima do que aconteceu lá nesse meio-tempo, e isso se perderia. Vocês podem gravar uma cópia da partida, como ela está agora, com o grupo desta aventura; a original fica como está.",
                        ". This adventure's loot stays out of it: the party would go back over what happened there in the meantime, and that would be lost. You can create a copy of that game, as it is now, with this adventure's party; the original stays as it is."), _texto);
            else if (_situacao == Situacao.Sumiu)
                GUILayout.Label(T("A partida «", "The game “") + _fimOrigem.Rotulo + T("» foi apagada (ou a ranhura dela guarda outra partida). O grupo desta aventura só pode ser descartado.", "” was deleted (or its slot holds another game). This adventure's party can only be discarded."), _texto);
            if (_aviso != null) GUILayout.Label(_aviso, _texto);
            GUILayout.Space(8f);
            string erro = null; bool feito = false;
            // (v333: as três respostas, como no quadro do jogo)
            if (GUILayout.Button(T("Manter como está", "Keep it as it is"), _botao, GUILayout.Height(44f)))
            { Log.Info("grupo do fim descartado"); feito = true; }
            if (_situacao == Situacao.Igual && GUILayout.Button(T("Adicionar itens encontrados", "Add the items found"), _botao, GUILayout.Height(44f)))
            { try { erro = LevarAoSave(); } catch (Exception ex) { Log.Erro("levando o grupo ao save", ex); erro = ex.Message; } feito = erro == null; }
            if (_situacao != Situacao.Sumiu && GUILayout.Button(T("Salvar como novo grupo", "Save as a new party"), _botao, GUILayout.Height(44f)))
            { try { erro = NovoSave(); } catch (Exception ex) { Log.Erro("criando o save novo", ex); erro = ex.Message; } feito = erro == null; }
            GUILayout.EndArea();
            if (erro != null) _aviso = erro;
            if (feito) { Reserva = false; _fim = null; _fimOrigem = null; _fimNome = null; _aviso = null; try { Menu.PainelMapas.Reler(); } catch { } }
        }
    }
}
