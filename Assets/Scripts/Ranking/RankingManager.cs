using System;
using Unity.Collections;
using Unity.Netcode;
using UnityEngine;

namespace CrosswalkRun
{
    public struct PlayerScoreData : INetworkSerializable, IEquatable<PlayerScoreData>
    {
        public ulong ClientId;
        public FixedString32Bytes PlayerName;
        public int Score;

        public void NetworkSerialize<T>(BufferSerializer<T> serializer) where T : IReaderWriter
        {
            serializer.SerializeValue(ref ClientId);
            serializer.SerializeValue(ref PlayerName);
            serializer.SerializeValue(ref Score);
        }

        public bool Equals(PlayerScoreData other) => ClientId == other.ClientId;
    }

    public class RankingManager : NetworkBehaviour
    {
        public static RankingManager Instance { get; private set; }

        public NetworkList<PlayerScoreData> ScoreList;
        public NetworkList<PlayerScoreData> RoundScoreList;

        // ★ 현재 몇 번째 라운드인지 기억 (기본값 1)
        public NetworkVariable<int> CurrentRound = new NetworkVariable<int>(1);

        [Header("미니게임 씬 흐름 설정")]
        [Tooltip("순서대로 1~4라운드 미니게임 씬 이름을 적어주세요.")]
        public string[] MiniGameScenes = new string[4] { "CrosswalkRun", "Game2", "Game3", "Game4" };
        public string TitleSceneName = "TitleScene";

        private void Awake()
        {
            if (Instance != null && Instance != this)
            {
                Destroy(gameObject);
                return;
            }
            Instance = this;
            DontDestroyOnLoad(gameObject);

            ScoreList = new NetworkList<PlayerScoreData>();
            RoundScoreList = new NetworkList<PlayerScoreData>();
        }

        public void BeginRound()
        {
            if (!IsServer) return;
            RoundScoreList.Clear();
            foreach (ulong id in NetworkManager.ConnectedClientsIds)
            {
                string name = PartyRoster.Current != null ? PartyRoster.Current.NameFor(id, $"Player {id}") : $"Player {id}";
                RoundScoreList.Add(new PlayerScoreData { ClientId = id, PlayerName = name, Score = 0 });
            }
        }

        public void AddScore(ulong clientId, string playerName, int points)
        {
            if (!IsServer) return;
            // 모든 미니게임은 점수 저장 시 동일한 참가자 닉네임을 사용한다.
            if (PartyRoster.Current != null) playerName = PartyRoster.Current.NameFor(clientId, playerName);

            AddToList(RoundScoreList, clientId, playerName, points);
            AddToList(ScoreList, clientId, playerName, points);
        }

        private static void AddToList(NetworkList<PlayerScoreData> list, ulong clientId, string playerName, int points)
        {
            for (int i = 0; i < list.Count; i++)
            {
                if (list[i].ClientId == clientId)
                {
                    var data = list[i];
                    data.Score += points;
                    data.PlayerName = playerName;
                    list[i] = data;
                    return;
                }
            }

            list.Add(new PlayerScoreData
            {
                ClientId = clientId,
                PlayerName = playerName,
                Score = points
            });
        }
    }
}
