# Hearts of RimWorld - VVE Air Wings (RimWorld 1.7)

Совместимое дополнение для Hearts of RimWorld - Grand Strategy Overhaul. Добавляет пять машин VVE в стратегическую авиацию HoR.

| Машина | Назначение | Дальность HoR | Множитель боевой силы |
|---|---|---:|---:|
| Боевая птица / Warbird | Истребитель | 18 | 0,88 |
| Контрабандист / Smuggler | Лёгкая поддержка | 13 | 0,72 |
| Комар / Mosquito | Усиленная поддержка | 15 | 1,08 |
| Луи / Louie | Тяжёлая поддержка | 17 | 1,22 |
| Чероки / Cherokee | Дальний бомбардировщик | 22 | 1,00 |

Cherokee и Louie в исходном VVE Tier 3 являются вертолётами. В авиакрыльях HoR они используются как стратегические ударные платформы по задумке этого дополнения.

## Сборка и готовый ZIP

GitHub Actions собирает DLL для RimWorld 1.7 с .NET 10, официальными reference assemblies RimRef и Harmony compile-time reference. После успешной сборки создаётся ZIP, содержащий папку мода, XML-определения и `1.7/Assemblies/VVEAirWingsForHoR.dll`.

## Установка

1. Скачайте ZIP из Actions → успешный запуск → Artifacts.
2. Распакуйте папку `HeartsOfRimWorld_VVE_AirWings` в `RimWorld/Mods`.
3. Включите Harmony, Vehicle Framework, Vanilla Vehicles Expanded, VVE Tier 3 и Hearts of RimWorld.
4. Включите это дополнение после всех зависимостей.
5. Перед проверкой сделайте резервную копию сохранения.

Дополнение расширяет стратегические авиакрылья Hearts of RimWorld. Оно не превращает VVE-машины в управляемые пешки на тактической карте.