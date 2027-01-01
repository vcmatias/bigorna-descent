using System;
using System.Linq;
using System.Reflection;
using FFG.Core;
using FFG.D3;
using FFG.D3.Titlescene;
using UnityEngine.UI;

namespace Bigorna.Campanha
{
    /// <summary>
    /// v387: o jogo recusa uma campanha nova com dez partidas gravadas (PartyNameController.OnEmbarkClicked) e manda apagar uma.
    /// As partidas das campanhas da comunidade e dos mapas oneshot ocupam ranhuras, e o Bigorna as tira da tela "Carregar
    /// campanha": o limite chegava por causa delas, e a mesa nao achava o que apagar. Aqui so contam as partidas do proprio jogo;
    /// com dez delas, ou com menos de dez ranhuras ao todo, quem responde ao botao e o jogo.
    /// </summary>
    public static class LimiteDeRanhuras
    {
        const int Limite = 10;
        static PartyNameController _feito;

        static TitlesceneController Cena => SingletonBehaviour<TitlesceneController>.IsInitialized ? SingletonBehaviour<TitlesceneController>.Instance : null;

        public static void Batimento()
        {
            if (Jogo.CenaAtual() != Scene.Titlescene) { _feito = null; return; }
            var pn = Cena?.PartyName; if (pn == null || pn == _feito || !pn.gameObject.activeInHierarchy) return;
            _feito = pn;
            foreach (var b in pn.GetComponentsInChildren<Button>(true))
            {
                var e = b.onClick; bool dele = false;
                for (int i = 0; i < e.GetPersistentEventCount(); i++) if (e.GetPersistentMethodName(i) == nameof(PartyNameController.OnEmbarkClicked)) dele = true;
                if (!dele) continue;
                b.onClick = new Button.ButtonClickedEvent();
                b.onClick.AddListener(() => Partir(pn));
                Log.Info("nova campanha: o limite de partidas conta só as do jogo");
                return;
            }
        }

        static void Partir(PartyNameController pn)
        {
            bool nosso = false;
            try
            {
                var s = SingletonBehaviour<SaveLoadController>.Instance;
                var todas = s.GetExistingIndexes(true);
                if (!string.IsNullOrEmpty(pn.InputPartyName.text) && todas.Count >= Limite)
                {
                    SavesDaComunidade.ClassificarTodas();
                    var fora = SavesDaComunidade.Infos().Where(kv => SavesDaComunidade.DaComunidade(kv.Key, kv.Value)).Select(kv => kv.Key).ToList();
                    int doJogo = todas.Count(i => !fora.Contains(i));
                    Log.Info("nova campanha: " + todas.Count + " partida(s) gravada(s), " + doJogo + " do jogo (limite " + Limite + ")");
                    nosso = doJogo < Limite;
                }
            }
            catch (Exception ex) { Log.Erro("limite de partidas", ex); nosso = false; }
            if (!nosso) { pn.OnEmbarkClicked(); return; }
            try { Comecar(pn); } catch (Exception ex) { Log.Erro("nova campanha", ex); pn.OnEmbarkClicked(); }
        }

        /// <summary>O mesmo que o jogo faz em OnEmbarkClicked depois de conferir o nome e o limite.</summary>
        static void Comecar(PartyNameController pn)
        {
            const BindingFlags privado = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
            var som = SingletonBehaviour<PersistentGameObject>.Instance.Audio;
            var nova = new SerializedGame(pn.CampaignSelection); nova.Initialize(); nova.PartyName = pn.InputPartyName.text;
            var campanha = UserCollectionManager.GetCampaign(pn.CampaignSelection, true);
            if (campanha != null) nova.ActiveDestinationIds.Add(campanha.StartingQuest.Id);
            if (campanha != null && campanha.Act != 0) typeof(PartyNameController).GetMethod("AddPriorInformationToSerializedGame", privado).Invoke(pn, new object[] { nova });
            som.PostEvent("UI_Click"); som.PostEvent("UI_Embark");
            SingletonBehaviour<GameData>.Instance.CurrentSaveIndex = SingletonBehaviour<SaveLoadController>.Instance.GetFirstFreeIndex();
            var ui = SingletonBehaviour<UIGame>.Instance;
            ui.DifficultySelectDialog.StageGameData(nova);
            ui.OnDifficultySelectButtonClicked(false, () => { if (pn != null && pn.InputPartyName != null) pn.InputPartyName.text = ""; });
            Log.Info("nova campanha: «" + nova.PartyName + "» na ranhura " + SingletonBehaviour<GameData>.Instance.CurrentSaveIndex);
        }
    }
}
