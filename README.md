# THAW — Frozen Moon Mining Game

## Концепт
Игра на Unity: таешь лёд на замёрзшей луне, вода = валюта, хрупкие находки = деньги.

**Линейка**: SHRED A BILLION → Moon Sweepers → How They Built the Pyramids.

## Стек
- Unity 6000.6.11f1 (URP)
- Input System (UnityEngine.InputSystem)
- Procedural ice textures (512×512, RGBA32)
- AAA lighting (4 cascades, 4096, ACES tonemapping)

## Структура проекта
```
Assets/
├── Thaw/          # Основная игра (Ice, Melt, Player)
├── Water/         # Водяная система (друг)
├── Inventory/     # Инвентарь (друг)
├── UI/            # UI Toolkit (друг)
├── Audio/         # Звук (друг)
├── Core/          # Общие интерфейсы и SO
└── Scenes/        # Сцены (каждый — владелец своей)
```

## Быстрый старт
1. `git clone https://github.com/<user>/thaw-game.git`
2. Открыть в Unity Hub → Add project
3. Запустить сцену `Assets/Scenes/SampleScene.unity`

## Разработка
- **Ты**: `Assets/Thaw/` — лёд, таяние, игрок, шейдеры
- **Друг**: `Assets/Water/`, `Assets/UI/`, `Assets/Inventory/`, `Assets/Audio/`
- **Общее**: `Assets/Core/` — интерфейсы, ScriptableObjects

### Правила
- Не работать одновременно в одной сцене
- Перед работой: `git pull --rebase origin main`
- После работы: `git add Assets/Thaw/ && git commit -m "feat: ..." && git push`
- Большие ассеты (>5MB) — через Git LFS (уже настроено в `.gitattributes`)