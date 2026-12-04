using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using MixedSpace.REST;
using MixedSpace.ServiceContracts;
using UnityEngine;

namespace MixedSpace.XR
{
    /// <summary>
    /// 记录实际定位调用和启动配置；只复制诊断字段，不序列化含凭据的请求或运行时对象。
    /// Records localization calls and startup settings using credential-free diagnostic projections.
    /// </summary>
    internal sealed class MixedSpaceLocalizationDiagnostics
    {
        private readonly string m_RuntimeId = Guid.NewGuid().ToString("N");
        private readonly string m_ConfigPath;
        private readonly string m_CallsPath;
        private readonly string m_LocalVersion;
        private readonly Action<string, string> m_Append;
        private readonly Action<string, string> m_WriteConfiguration;
        private readonly Func<object, string> m_Serialize;
        private readonly Func<object, string> m_SerializeConfiguration;
        private readonly Action<Exception> m_ReportFailure;
        private bool m_ReportedFailure;

        internal MixedSpaceLocalizationDiagnostics(string configPath, string callsPath, string localVersion,
            Action<string, string> append = null, Action<string, string> writeConfiguration = null,
            Func<object, string> serialize = null, Action<Exception> reportFailure = null)
        {
            m_ConfigPath = configPath ?? throw new ArgumentNullException(nameof(configPath));
            m_CallsPath = callsPath ?? throw new ArgumentNullException(nameof(callsPath));
            m_LocalVersion = localVersion ?? "unavailable";
            m_Append = append ?? MixedSpacePoseJournalWriter.Append;
            m_WriteConfiguration = writeConfiguration ?? WriteConfigurationFile;
            m_Serialize = serialize ?? (value => JsonUtility.ToJson(value));
            m_SerializeConfiguration = serialize ?? (value => JsonUtility.ToJson(value, true));
            m_ReportFailure = reportFailure ?? (error =>
                MixedSpaceLogger.LogWarning($"Localization diagnostic write failed ({error.GetType().Name})."));
        }

        internal static MixedSpaceLocalizationDiagnostics Create(MixedSpaceRuntimeConfiguration configuration,
            string localVersion, string adapter)
        {
            if (configuration == null || !configuration.WritePoseLogs) return null;
            return CreateEnabled(configuration, localVersion, adapter);
        }

        private static MixedSpaceLocalizationDiagnostics CreateEnabled(MixedSpaceRuntimeConfiguration configuration,
            string localVersion, string adapter)
        {
            try
            {
                var diagnostics = new MixedSpaceLocalizationDiagnostics(
                    MixedSpacePoseLogFiles.GetPath("localization_config_" + Guid.NewGuid().ToString("N") + ".json"),
                    MixedSpacePoseLogFiles.GetPath("localization_calls.json"), localVersion);
                diagnostics.SaveConfiguration(configuration, adapter, Application.unityVersion, SystemInfo.deviceModel);
                return diagnostics;
            }
            catch (Exception error)
            {
                MixedSpaceLogger.LogWarning($"Could not prepare localization diagnostics ({error.GetType().Name}).");
                return null;
            }
        }

        internal void SaveConfiguration(MixedSpaceRuntimeConfiguration configuration, string adapter,
            string unityVersion, string deviceModel)
        {
            try
            {
                MixedSpaceSolverType activeSolver = configuration.LocalizationMode == MixedSpaceLocalizationMode.Cloud
                    ? configuration.Cloud.SolverType : configuration.OnDevice.SolverType;
                MixedSpacePoseFusionConfig fusion = configuration.PoseFusionConfig;
                var snapshot = new ConfigurationEntry
                {
                    runtime_id = m_RuntimeId, recorded_at_utc = UtcNow(),
                    localization_mode = configuration.LocalizationMode.ToString(),
                    environment = MixedSpaceEnvironment.UseTestEnvironment ? "Test" : "Production",
                    native_server_id = MixedSpaceEnvironment.XrLocServerId,
                    configuration_scope = "runtime_start", active_solver_name = activeSolver.ToString(),
                    active_solverType = MixedSpaceSolver.ToFlags(activeSolver),
                    four_dof_requested = (MixedSpaceSolver.ToFlags(activeSolver) & 1) != 0,
                    adapter = adapter, unity_version = unityVersion, device_model = deviceModel,
                    local_xrloc_version = m_LocalVersion, server_xrloc_version = "not_reported",
                    call_log_file = Path.GetFileName(m_CallsPath), write_pose_logs = configuration.WritePoseLogs,
                    on_device = Settings(configuration.OnDevice.SolverType, configuration.OnDevice.PriorScale,
                        configuration.OnDevice.PriorRadius, configuration.OnDevice.FilterRadius),
                    cloud = Settings(configuration.Cloud.SolverType, configuration.Cloud.PriorScale,
                        configuration.Cloud.PriorRadius, 0),
                    cloud_offline_fallback = Settings(configuration.Cloud.SolverType, configuration.Cloud.PriorScale,
                        configuration.Cloud.PriorRadius, 0),
                    geographic = Settings(configuration.Geo.SolverType, configuration.Geo.PriorScale,
                        configuration.Geo.PriorRadius, 0),
                    pose_fusion = new FusionSettingsEntry
                    {
                        x_axis_angle_threshold = fusion.x_axis_angle_threshold,
                        z_axis_angle_threshold = fusion.z_axis_angle_threshold,
                        refine_threshold_dist = fusion.refine_threshold_dist,
                        diff_trans_threshold = fusion.diff_trans_threshold,
                        refine_threshold_angle = fusion.refine_threshold_angle,
                        diff_angle_threshold = fusion.diff_angle_threshold,
                        enable_three_dof = fusion.enable_three_dof
                    }
                };
                m_WriteConfiguration(m_ConfigPath, m_SerializeConfiguration(snapshot));
            }
            catch (Exception error) { ReportFailure(error); }
        }

        internal Call BeginNative(MixedSpaceCaptureProfile profile, int[] mapIds, int solver,
            MixedSpaceXrLocImage image, MixedSpaceXrLocCamera camera, float[] rotation,
            MixedSpaceXrLocPosePrior? prior)
        {
            try
            {
                var input = new Input
                {
                    solverType = solver, mapIds = mapIds.Select(id => new SDKMapId { id = id }).ToArray(),
                    camera_rotation_xyzw = rotation?.Select(value => (double)value).ToArray(),
                    fx = camera.fx, fy = camera.fy, ox = camera.cx, oy = camera.cy,
                    distortion = new[] { camera.k1, camera.k2, camera.p1, camera.p2 },
                    rotation_angle_supplied = true, rotation_angle = image.rotationAngle,
                    image_stride_bytes = image.stride, image_format = image.format.ToString(),
                    filter_radius_supplied = prior.HasValue
                };
                if (rotation != null && rotation.Length == 4)
                {
                    input.qx = rotation[0]; input.qy = rotation[1];
                    input.qz = rotation[2]; input.qw = rotation[3];
                }
                if (prior is MixedSpaceXrLocPosePrior p)
                {
                    input.priorMapId = p.mapId;
                    input.priorX = p.x; input.priorY = p.y; input.priorZ = p.z;
                    input.priorScaleX = p.scaleX; input.priorScaleY = p.scaleY; input.priorScaleZ = p.scaleZ;
                    input.priorRadius = p.radius; input.filterRadius = p.filterRadius;
                }
                return Begin("on_device", prior.HasValue ? "XrLocLocalizeWithPrior" : "XrLocLocalize", profile, input);
            }
            catch (Exception error) { ReportFailure(error); return null; }
        }

        internal Call BeginCloud(MixedSpaceCaptureProfile profile, SDKLocalizeRequest request, int imageBytes)
        {
            try
            {
                var input = CloudInput(request.solverType, request.mapIds,
                    request.qx, request.qy, request.qz, request.qw,
                    request.fx, request.fy, request.ox, request.oy,
                    request.priorMapId, request.priorX, request.priorY, request.priorZ,
                    request.priorScaleX, request.priorScaleY, request.priorScaleZ,
                    request.priorRadius, request.priorNeighborCountMin, request.priorNeighborCountMax, imageBytes);
                return Begin("cloud", "localize", profile, input);
            }
            catch (Exception error) { ReportFailure(error); return null; }
        }

        internal Call BeginGeo(MixedSpaceCaptureProfile profile, SDKGeoPoseRequest request, int imageBytes)
        {
            try
            {
                var input = CloudInput(request.solverType, request.mapIds,
                    request.qx, request.qy, request.qz, request.qw,
                    request.fx, request.fy, request.ox, request.oy,
                    request.priorMapId, request.priorX, request.priorY, request.priorZ,
                    request.priorScaleX, request.priorScaleY, request.priorScaleZ,
                    request.priorRadius, request.priorNeighborCountMin, request.priorNeighborCountMax, imageBytes);
                return Begin("cloud", "geopose", profile, input);
            }
            catch (Exception error) { ReportFailure(error); return null; }
        }

        private static Input CloudInput(int solver, SDKMapId[] maps, double qx, double qy, double qz, double qw,
            double fx, double fy, double ox, double oy, int priorMapId, double px, double py, double pz,
            double sx, double sy, double sz, double radius, int neighborsMin, int neighborsMax, int bytes) => new Input
        {
            solverType = solver, mapIds = maps == null ? Array.Empty<SDKMapId>() : (SDKMapId[])maps.Clone(),
            qx = qx, qy = qy, qz = qz, qw = qw, camera_rotation_xyzw = new[] { qx, qy, qz, qw },
            fx = fx, fy = fy, ox = ox, oy = oy, encoded_image_bytes = bytes,
            priorMapId = priorMapId, priorX = px, priorY = py, priorZ = pz,
            priorScaleX = sx, priorScaleY = sy, priorScaleZ = sz, priorRadius = radius,
            priorNeighborCountMin = neighborsMin, priorNeighborCountMax = neighborsMax
        };

        private Call Begin(string mode, string api, MixedSpaceCaptureProfile profile, Input input)
        {
            input.four_dof_requested = (input.solverType & 1) != 0;
            input.position_prior_supplied = input.priorMapId > 0;
            input.rotation_prior_finite_nonzero = ValidRotation(input.camera_rotation_xyzw, out input.rotation_quaternion_norm);
            input.rotation_prior_unit_length = input.rotation_prior_finite_nonzero && Math.Abs(input.rotation_quaternion_norm - 1) <= 1e-3;
            input.image_rotation_source = mode == "cloud" ? "server_defined"
                : input.four_dof_requested && input.rotation_prior_finite_nonzero ? "camera_rotation" : "rotation_angle";
            var call = new Call
            {
                runtime_id = m_RuntimeId, call_id = Guid.NewGuid().ToString("N"), stage = "request",
                mode = mode, api = api, local_xrloc_version = m_LocalVersion,
                frame_timestamp_ns = profile.CapturedAtNanoseconds, input = input,
                capture = new Capture
                {
                    width = profile.PixelWidth, height = profile.PixelHeight, channels = profile.ChannelCount,
                    pixel_format = profile.PixelFormat.ToString(),
                    tracker_position_xyz = new[] { profile.TrackerPosition.x, profile.TrackerPosition.y, profile.TrackerPosition.z },
                    tracker_rotation_xyzw = QuaternionValues(profile.TrackerRotation),
                    display_rotation_xyzw = QuaternionValues(profile.DisplayRotation),
                    native_image_rotation_angle_hint_supplied = profile.NativeImageRotationAngle.HasValue,
                    native_image_rotation_angle_hint = profile.NativeImageRotationAngle ?? 0
                }
            };
            Write(call);
            return call;
        }

        internal void CompleteNative(Call call, int status, MixedSpaceXrLocPose pose, long elapsedMs) =>
            Complete(call, new Output
            {
                native_status_supplied = true, native_status = status,
                success = pose.success != 0, usable_result = status == 0 && pose.success != 0,
                mapId = pose.mapId, confidence = pose.confidence,
                position_xyz = pose.success != 0 ? new[] { pose.px, pose.py, pose.pz } : Array.Empty<double>(),
                rotation_row_major = pose.success != 0 ? new[] { pose.r00, pose.r01, pose.r02, pose.r10, pose.r11, pose.r12, pose.r20, pose.r21, pose.r22 } : Array.Empty<double>(),
                error_state = status == 0 ? "none" : "native_error"
            }, elapsedMs);

        internal void CompleteCloud(Call call, SDKLocalizeResult result, long elapsedMs) =>
            Complete(call, new Output
            {
                success = result.success, usable_result = result.error == "none" && result.success && result.map > 0,
                mapId = result.map, confidence = result.confidence,
                position_xyz = result.success ? new[] { (double)result.px, result.py, result.pz } : Array.Empty<double>(),
                rotation_row_major = result.success ? new[] { (double)result.r00, result.r01, result.r02, result.r10, result.r11, result.r12, result.r20, result.r21, result.r22 } : Array.Empty<double>(),
                error_state = ErrorState(result.error)
            }, elapsedMs);

        internal void CompleteGeo(Call call, SDKGeoPoseResult result, long elapsedMs) =>
            Complete(call, new Output
            {
                success = result.success, usable_result = result.error == "none" && result.success && result.map > 0,
                mapId = result.map, error_state = ErrorState(result.error),
                geodetic_latitude_longitude_height = result.success ? new[] { result.latitude, result.longitude, result.ellipsoidHeight } : Array.Empty<double>(),
                ecef_rotation_wxyz = result.success && result.quaternion != null ? (float[])result.quaternion.Clone() : Array.Empty<float>()
            }, elapsedMs);

        private void Complete(Call call, Output output, long elapsedMs)
        {
            if (call == null) return;
            try
            {
                call.stage = "response"; call.output = output; call.elapsed_ms = elapsedMs;
                Write(call);
            }
            catch (Exception error) { ReportFailure(error); }
        }

        internal void Failed(Call call, Exception error, long elapsedMs)
        {
            if (call == null) return;
            try
            {
                call.stage = error is OperationCanceledException ? "cancelled" : "exception";
                call.exception_type = error?.GetType().FullName;
                if (error is MixedSpaceCloudRequestException cloudError)
                {
                    call.failure_kind = cloudError.Kind.ToString();
                    call.http_status_supplied = cloudError.StatusCode.HasValue;
                    call.http_status = cloudError.StatusCode ?? 0;
                }
                call.elapsed_ms = elapsedMs;
                Write(call);
            }
            catch (Exception loggingError) { ReportFailure(loggingError); }
        }

        private void Write(Call call)
        {
            call.recorded_at_utc = UtcNow();
            call.host_timestamp_ns = (long)(Stopwatch.GetTimestamp() * (1000000000d / Stopwatch.Frequency));
            m_Append(m_CallsPath, m_Serialize(call));
        }

        private static string UtcNow() => DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture);
        private static string ErrorState(string error) => error == "none" ? "none" : string.IsNullOrEmpty(error) ? "missing" : "server_error";
        private static float[] QuaternionValues(Quaternion q) => new[] { q.x, q.y, q.z, q.w };
        private static bool ValidRotation(double[] values, out double norm)
          {
            norm = 0;
            if (values == null || values.Length != 4) return false;
            foreach (double value in values)
            {
                if (double.IsNaN(value) || double.IsInfinity(value)) return false;
                norm += value * value;
            }
            norm = Math.Sqrt(norm);
            return norm > 1e-8 && !double.IsInfinity(norm);
        }

        private static SettingsEntry Settings(MixedSpaceSolverType solver, Vector3 scale, float radius, float filter) =>
            new SettingsEntry { solver_name = solver.ToString(), solverType = MixedSpaceSolver.ToFlags(solver),
                four_dof_requested = (MixedSpaceSolver.ToFlags(solver) & 1) != 0,
                prior_scale_xyz = new[] { scale.x, scale.y, scale.z }, prior_radius = radius, filter_radius = filter };

        private static void WriteConfigurationFile(string path, string json)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            File.WriteAllText(path, json, new System.Text.UTF8Encoding(false));
        }

        private void ReportFailure(Exception error)
        {
            if (m_ReportedFailure) return;
            m_ReportedFailure = true;
            try { m_ReportFailure(error); }
            catch (Exception) { }
        }

        [Serializable] internal sealed class ConfigurationEntry
        {
            public int schema_version = 1;
            public string runtime_id, recorded_at_utc, localization_mode, adapter, unity_version, device_model;
            public string configuration_scope, active_solver_name;
            public string environment;
            public int native_server_id;
            public int active_solverType;
            public bool four_dof_requested;
            public string local_xrloc_version, server_xrloc_version, call_log_file;
            public bool write_pose_logs;
            public SettingsEntry on_device, cloud, cloud_offline_fallback, geographic;
            public FusionSettingsEntry pose_fusion;
        }
        [Serializable] internal sealed class FusionSettingsEntry
        {
            public float x_axis_angle_threshold, z_axis_angle_threshold, refine_threshold_dist;
            public float diff_trans_threshold, refine_threshold_angle, diff_angle_threshold;
            public bool enable_three_dof;
        }
        [Serializable] internal sealed class SettingsEntry
        {
            public string solver_name;
            public int solverType;
            public bool four_dof_requested;
            public float[] prior_scale_xyz;
            public float prior_radius, filter_radius;
        }
        [Serializable] internal sealed class Call
        {
            public int schema_version = 1;
            public string runtime_id, call_id, stage, mode, api, local_xrloc_version, recorded_at_utc;
            public long frame_timestamp_ns, host_timestamp_ns, elapsed_ms;
            public Capture capture;
            public Input input;
            public Output output;
            public string exception_type;
            public string failure_kind;
            public bool http_status_supplied;
            public int http_status;
        }
        [Serializable] internal sealed class Capture
        {
            public int width, height, channels;
            public string pixel_format;
            public float[] tracker_position_xyz, tracker_rotation_xyzw, display_rotation_xyzw;
            public bool native_image_rotation_angle_hint_supplied;
            public int native_image_rotation_angle_hint;
        }
        [Serializable] internal sealed class Input
        {
            public int solverType;
            public bool four_dof_requested, rotation_prior_finite_nonzero, rotation_prior_unit_length, position_prior_supplied;
            public SDKMapId[] mapIds;
            public double qx, qy, qz, qw;
            public double[] camera_rotation_xyzw;
            public double rotation_quaternion_norm;
            public double fx, fy, ox, oy;
            public double[] distortion;
            public bool rotation_angle_supplied;
            public int rotation_angle, image_stride_bytes, encoded_image_bytes;
            public string image_format, image_rotation_source;
            public int priorMapId, priorNeighborCountMin, priorNeighborCountMax;
            public double priorX, priorY, priorZ, priorScaleX, priorScaleY, priorScaleZ, priorRadius;
            public bool filter_radius_supplied;
            public double filterRadius;
        }
        [Serializable] internal sealed class Output
        {
            public bool native_status_supplied, success, usable_result;
            public int native_status, mapId, confidence;
            public string error_state;
            public double[] position_xyz, rotation_row_major, geodetic_latitude_longitude_height;
            public float[] ecef_rotation_wxyz;
        }
    }
}
