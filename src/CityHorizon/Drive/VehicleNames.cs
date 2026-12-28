using System;

namespace CityHorizon
{
    /// <summary>
    /// Chinese display names for the vanilla road vehicles surfaced in the garage. The game's
    /// VehicleInfo prefabs only carry English asset names ("Sports-car", "hotdog-van", …);
    /// this table maps each of the 42 road vehicles to its Chinese name. Unknown prefabs (e.g.
    /// from other mods) simply fall back to the English prefab name.
    /// </summary>
    public static class VehicleNames
    {
        public static string ToZh(string en)
        {
            if (string.IsNullOrEmpty(en)) return en;
            switch (en.Trim())
            {
                // ---- cars / 轿车 ----
                case "Electric Car 01": return "电动车 01";
                case "Electric Car 02": return "电动车 02";
                case "Electric Car 03": return "电动车 03";
                case "Electric Car 04": return "电动车 04";
                case "Hatchback": return "掀背车";
                case "Sedan": return "轿车";
                case "Sports-car": return "跑车";

                // ---- vans & light vehicles / 厢式、轻型车 ----
                case "Ambulance": return "救护车";
                case "Camper Van 01": return "露营车 01";
                case "Camper Van 02": return "露营车 02";
                case "Hearse": return "灵车";
                case "Police Car": return "警车";
                case "Station-wagon": return "旅行车";
                case "Suv": return "SUV";

                // ---- buses / 公交车 ----
                case "ArticulatedBus01": return "铰接式公交车 01";
                case "ArticulatedBus02": return "铰接式公交车 02";
                case "ArticulatedBus03": return "铰接式公交车 03";
                case "Bus": return "公交车";
                case "Bus01": return "公交车 01";
                case "Bus02": return "公交车 02";
                case "Bus03": return "公交车 03";
                case "DoubleDeckerBus01": return "双层公交车 01";
                case "DoubleDeckerBus02": return "双层公交车 02";
                case "School Bus 01": return "校车 01";

                // ---- trucks & service vehicles / 货车与服务车辆 ----
                case "Bugspray Van": return "杀虫喷雾车";
                case "Camper Van 03": return "露营车 03";
                case "Donut Van": return "甜甜圈车";
                case "Fire Truck": return "消防车";
                case "Forestry Truck": return "林业卡车";
                case "Forestry Truck 02": return "林业卡车 02";
                case "Garbage Truck": return "垃圾车";
                case "hotdog-van": return "热狗车";
                case "Lorry": return "卡车";
                case "Lorry 02": return "卡车 02";
                case "Oil Truck": return "油罐车";
                case "Oil Truck 02": return "油罐车 02";
                case "Ore Truck": return "矿石卡车";
                case "Ore Truck 02": return "矿石卡车 02";
                case "Pie Van": return "馅饼车";
                case "Tractor": return "拖拉机";
                case "Van": return "厢式货车";
                case "Van 02": return "厢式货车 02";
                case "Scooter": return "小型踏板车";
                case "Personal Electric Transport Ride": return "个人电动代步车";
                case "Bicycle": return "自行车";
                case "Cargo Bike": return "货运自行车";
                default:
                    if (en.IndexOf("TukTuk", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        en.IndexOf("Tuk-Tuk", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        en.IndexOf("Auto Rickshaw", StringComparison.OrdinalIgnoreCase) >= 0)
                        return "嘟嘟车";
                    if (en.IndexOf("Bicycle", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        en.IndexOf("Bike", StringComparison.OrdinalIgnoreCase) >= 0)
                        return "自行车";
                    if (en.IndexOf("Scooter", StringComparison.OrdinalIgnoreCase) >= 0)
                        return "踏板车";
                    return en;
            }
        }
    }
}