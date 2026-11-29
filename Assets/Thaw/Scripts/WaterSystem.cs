using UnityEngine;

/// <summary>
/// Глобальная система воды — валюта игрока.
/// Висит на пустом GameObject "WaterSystem" в сцене.
/// MeltTool передаёт сюда дельту растопленной воды через GiveFromMelt.
/// </summary>
public class WaterSystem : MonoBehaviour
{
    public static WaterSystem Instance { get; private set; }

    /// <summary>Текущий запас воды у игрока.</summary>
    public float Water { get; private set; }

    /// <summary>Сколько воды суммарно растоплено за сессию.</summary>
    public float TotalMelted { get; private set; }

    /// <summary>Вызывается при любом изменении Water — подписка UI.</summary>
    public event System.Action<float> OnWaterChanged;

    void Awake()
    {
        if (Instance != null && Instance != this)
        {
            Debug.LogWarning("[WaterSystem] Дубликат синглтона удалён: " + gameObject.name);
            Destroy(gameObject);
            return;
        }
        Instance = this;
    }

    void OnDestroy()
    {
        if (Instance == this) Instance = null;
    }

    /// <summary>Добавить воду в запас.</summary>
    public void AddWater(float liters)
    {
        if (liters <= 0f) return;

        Water += liters;
        TotalMelted += liters;
        OnWaterChanged?.Invoke(Water);
    }

    /// <summary>Попытаться потратить воду. true — если хватило.</summary>
    public bool TrySpend(float cost)
    {
        if (cost <= 0f) return true;
        if (Water < cost) return false;

        Water -= cost;
        OnWaterChanged?.Invoke(Water);
        return true;
    }

    /// <summary>Точка входа для MeltTool: передать дельту растопленной воды.</summary>
    public void GiveFromMelt(float liters)
    {
        AddWater(liters);
    }
}
