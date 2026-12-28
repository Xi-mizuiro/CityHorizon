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
                case "Intercity Bus": return "城际巴士";
                case "Intercity Bus 02": return "城际巴士 02";
                case "Trolleybus 01": return "无轨电车 01";
                case "Trolleybus 02": return "无轨电车 02";
                case "Trolleybus 03": return "无轨电车 03";
                case "Articulated Trolley Bus 01": return "铰接式无轨电车 01";
                case "Articulated Trolley Bus 02": return "铰接式无轨电车 02";
                case "Articulated Trolley Bus 03": return "铰接式无轨电车 03";
                case "Articulated Trolley Bus 04": return "铰接式无轨电车 04";
                case "Articulated Trolley Bus 05": return "铰接式无轨电车 05";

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
                case "4WD Jeep": return "四驱越野车";
                case "4WD_Jeep": return "四驱越野车";
                case "Engineering Truck": return "工程车";
                case "Engineering_Truck": return "工程车";
                case "Waste Collection Truck": return "垃圾收集车";
                case "Waste Transfer Truck": return "垃圾转运车";
                case "Fish Truck 01": return "运鱼车 01";
                case "Van": return "厢式货车";
                case "Van 02": return "厢式货车 02";
                case "Scooter": return "小型踏板车";
                case "Personal Electric Transport Ride": return "个人电动代步车";
                case "Bicycle": return "自行车";
                case "Cargo Bike": return "货运自行车";

                // ---- rail stock / 轨道车辆 ----
                case "Tram": return "有轨电车";
                case "Tram01": return "有轨电车 01";
                case "Tram02": return "有轨电车 02";
                case "Tram03": return "有轨电车 03";
                case "Tram04": return "有轨电车 04";
                case "Tram05": return "有轨电车 05";
                case "Tram06": return "有轨电车 06";
                case "Tram07": return "有轨电车 07";
                case "Tram08": return "有轨电车 08";
                case "Tram09": return "有轨电车 09";
                case "Tram10": return "有轨电车 10";
                case "Tram11": return "有轨电车 11";
                case "Tram12": return "有轨电车 12";
                case "Metro": return "地铁列车";
                case "Metro01 Engine": return "地铁列车 01";
                case "Metro02 Engine": return "地铁列车 02";
                case "Metro03 Engine Long": return "地铁列车 03（长编组）";
                case "Metro03 Engine Short": return "地铁列车 03（短编组）";
                case "Metro04 Engine Long": return "地铁列车 04（长编组）";
                case "Metro04 Engine Short": return "地铁列车 04（短编组）";
                case "Monorail": return "单轨列车";
                case "Monorail01": return "单轨列车 01";
                case "Monorail02": return "单轨列车 02";
                case "Monorail Front": return "单轨列车车头";
                case "Train Engine": return "城际列车";
                case "Train Cargo Engine": return "货运列车";
                case "Train Cargo Engine 02": return "货运列车 02";
                case "Train01 Engine": return "经典列车";
                case "Steam Train": return "蒸汽列车";
                case "Cable Car": return "缆车";
                default:
                    if (en.StartsWith("Tram", StringComparison.OrdinalIgnoreCase))
                        return "有轨电车 " + en.Substring(4).Trim();
                    if (en.IndexOf("Tram", StringComparison.OrdinalIgnoreCase) >= 0)
                        return "有轨电车";
                    if (en.IndexOf("Metro", StringComparison.OrdinalIgnoreCase) >= 0)
                        return "地铁列车";
                    if (en.IndexOf("Monorail", StringComparison.OrdinalIgnoreCase) >= 0)
                        return "单轨列车";
                    if (en.IndexOf("Train", StringComparison.OrdinalIgnoreCase) >= 0)
                        return "列车";
                    if (en.IndexOf("Cable Car", StringComparison.OrdinalIgnoreCase) >= 0)
                        return "缆车";
                    if (en.IndexOf("Trolley", StringComparison.OrdinalIgnoreCase) >= 0)
                        return "无轨电车";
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