using System;
using System.IO;

namespace MotionControl.EquipmentProjects
{
    public sealed partial class MachineProjectPackageService
    {
        private string CurrentProjectPath()
        {
            string machine = _store.GetMachineDirectory(_machineId);
            return Path.Combine(Path.GetDirectoryName(machine), MachineProjectCreationService.ProjectFileName);
        }

        private EquipmentProjectIdentity ReadCurrentProjectIdentity()
        {
            return MachineProjectCreationService.ReadProjectIdentity(CurrentProjectPath(), _machineId);
        }

        private static void RequireMatchingProjectIdentity(EquipmentProjectIdentity candidate, EquipmentProjectIdentity current)
        {
            if (candidate == null || current == null
                || !string.Equals(candidate.EquipmentId, current.EquipmentId, StringComparison.Ordinal))
                throw new InvalidDataException("工程包设备标识与当前设备不同，不能应用到既有工程。");
            if (!string.Equals(candidate.Name, current.Name, StringComparison.Ordinal))
                throw new InvalidDataException("工程包设备名称与当前 v2 根入口不同，请先核对工程身份。");
        }
    }
}
