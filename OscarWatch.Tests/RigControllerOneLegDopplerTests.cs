using OscarWatch.Core.Models;
using OscarWatch.Core.Radio;
using OscarWatch.Rig;

namespace OscarWatch.Tests;

public class RigControllerOneLegDopplerTests
{
  private static readonly SatelliteTransponderMode SsbMode = new()
  {
    DownlinkKHz = 435_667,
    UplinkKHz = 145_937.61,
    DownlinkMode = "USB",
    UplinkMode = "LSB",
    Doppler = "REV"
  };

  [Fact]
  public void Press_tx_fixed_leaves_uplink_on_radio_without_reprogramming()
  {
    var rig = new RecordingRigDriver();
    var controller = NewController(rig);
    var settings = LinearSettings();

    controller.Update(settings, BuildContext(0, DopplerStrategy.Full));
    Thread.Sleep(650);
    controller.PublishContext(settings, BuildContext(4.2), reinitializePass: false);
    for (var i = 0; i < 4; i++)
      controller.RunTrackingLoopOnce();

    var txBeforePress = rig.SubHz;
    var rxBeforePress = rig.MainHz;
    Assert.True(txBeforePress > 0);

    controller.PublishContext(settings, BuildContext(4.2, DopplerStrategy.DownlinkOnly), reinitializePass: false);
    controller.RunTrackingLoopOnce();

    Assert.Equal(txBeforePress, rig.SubHz);
    Assert.Equal(txBeforePress, controller.GetStatus().LastTransmitHz);
    Assert.NotEqual(
      ToHz(DopplerFrequencyCalculator.Compute(SsbMode, 4.2, 0, strategy: DopplerStrategy.DownlinkOnly).RadioTransmitKHz),
      rig.SubHz);

    controller.PublishContext(settings, BuildContext(8.0, DopplerStrategy.DownlinkOnly), reinitializePass: false);
    for (var i = 0; i < 4; i++)
      controller.RunTrackingLoopOnce();

    Assert.Equal(txBeforePress, rig.SubHz);
    Assert.NotEqual(rxBeforePress, rig.MainHz);
  }

  [Fact]
  public void Press_rx_fixed_leaves_downlink_on_radio_without_reprogramming()
  {
    var rig = new RecordingRigDriver();
    var controller = NewController(rig);
    var settings = LinearSettings();

    controller.Update(settings, BuildContext(0, DopplerStrategy.Full));
    Thread.Sleep(650);
    controller.PublishContext(settings, BuildContext(4.2), reinitializePass: false);
    for (var i = 0; i < 4; i++)
      controller.RunTrackingLoopOnce();

    var rxBeforePress = rig.MainHz;
    var txBeforePress = rig.SubHz;

    controller.PublishContext(settings, BuildContext(4.2, DopplerStrategy.UplinkOnly), reinitializePass: false);
    controller.RunTrackingLoopOnce();

    Assert.Equal(rxBeforePress, rig.MainHz);
    Assert.Equal(rxBeforePress, controller.GetStatus().LastReceiveHz);
    Assert.NotEqual(
      ToHz(DopplerFrequencyCalculator.Compute(SsbMode, 4.2, 0, strategy: DopplerStrategy.UplinkOnly).RadioReceiveKHz),
      rig.MainHz);

    controller.PublishContext(settings, BuildContext(8.0, DopplerStrategy.UplinkOnly), reinitializePass: false);
    for (var i = 0; i < 4; i++)
      controller.RunTrackingLoopOnce();

    Assert.Equal(rxBeforePress, rig.MainHz);
    Assert.NotEqual(txBeforePress, rig.SubHz);
  }

  [Fact]
  public void Tx_fixed_offset_change_moves_uplink()
  {
    var rig = new RecordingRigDriver();
    var controller = NewController(rig);
    var settings = LinearSettings();

    controller.Update(settings, BuildContext(0, DopplerStrategy.DownlinkOnly));
    Thread.Sleep(650);
    var txAfterInit = rig.SubHz;

    controller.PublishContext(
      settings,
      BuildContext(0, DopplerStrategy.DownlinkOnly, transmitOffsetKHz: 2.0),
      reinitializePass: false);
    for (var i = 0; i < 6; i++)
      controller.RunTrackingLoopOnce();

    var expectedTx = ToHz(DopplerFrequencyCalculator.Compute(
      SsbMode, 0, 0, transmitOffsetKHz: 2.0, strategy: DopplerStrategy.DownlinkOnly).RadioTransmitKHz);
    Assert.NotEqual(txAfterInit, rig.SubHz);
    Assert.InRange(rig.SubHz, expectedTx - 50, expectedTx + 50);
  }

  [Fact]
  public void Rx_fixed_offset_change_moves_downlink()
  {
    var rig = new RecordingRigDriver();
    var controller = NewController(rig);
    var settings = LinearSettings();

    controller.Update(settings, BuildContext(0, DopplerStrategy.UplinkOnly));
    Thread.Sleep(650);
    var rxAfterInit = rig.MainHz;

    controller.PublishContext(
      settings,
      BuildContext(0, DopplerStrategy.UplinkOnly, receiveOffsetKHz: -1.5),
      reinitializePass: false);
    for (var i = 0; i < 6; i++)
      controller.RunTrackingLoopOnce();

    var expectedRx = ToHz(DopplerFrequencyCalculator.Compute(
      SsbMode, 0, receiveOffsetKHz: -1.5, strategy: DopplerStrategy.UplinkOnly).RadioReceiveKHz);
    Assert.NotEqual(rxAfterInit, rig.MainHz);
    Assert.InRange(rig.MainHz, expectedRx - 50, expectedRx + 50);
  }

  [Fact]
  public void Tx_fixed_receive_dial_retune_programs_new_uplink()
  {
    var rig = new RecordingRigDriver();
    var controller = NewController(rig);
    var settings = LinearSettings();

    controller.Update(settings, BuildContext(0, DopplerStrategy.DownlinkOnly));
    Thread.Sleep(650);
    var txAtPress = rig.SubHz;

    rig.MainHz += 2_000;
    for (var i = 0; i < 14; i++)
      controller.RunTrackingLoopOnce();

    Assert.NotEqual(txAtPress, rig.SubHz);
    var status = controller.GetStatus();
    Assert.InRange(status.ManualReceiveAdjustKHz, 1.9, 2.1);
  }

  [Fact]
  public void Return_to_full_resumes_doppler_on_both_legs()
  {
    var rig = new RecordingRigDriver();
    var controller = NewController(rig);
    var settings = LinearSettings();

    controller.Update(settings, BuildContext(0, DopplerStrategy.Full));
    Thread.Sleep(650);
    controller.PublishContext(settings, BuildContext(4.2, DopplerStrategy.DownlinkOnly), reinitializePass: false);
    for (var i = 0; i < 4; i++)
      controller.RunTrackingLoopOnce();

    var frozenTx = rig.SubHz;
    controller.PublishContext(settings, BuildContext(6.5, DopplerStrategy.DownlinkOnly), reinitializePass: false);
    for (var i = 0; i < 4; i++)
      controller.RunTrackingLoopOnce();
    Assert.Equal(frozenTx, rig.SubHz);

    controller.PublishContext(settings, BuildContext(6.5, DopplerStrategy.Full), reinitializePass: false);
    for (var i = 0; i < 6; i++)
      controller.RunTrackingLoopOnce();

    var expectedTx = ToHz(DopplerFrequencyCalculator.Compute(SsbMode, 6.5, 0).RadioTransmitKHz);
    Assert.InRange(rig.SubHz, expectedTx - 100, expectedTx + 100);
    Assert.NotEqual(frozenTx, rig.SubHz);
  }

  private static RigController NewController(RecordingRigDriver rig) =>
    new(_ => rig);

  private static RigSettings LinearSettings() => new()
  {
    Enabled = true,
    Type = RigType.IcomIc9700,
    Port = "COM1",
    DopplerThresholdLinearHz = 50,
    CatDelayMs = 0,
    InteractiveDialSettleMs = 200
  };

  private static RigTrackingContext BuildContext(
    double rangeRateKmPerSec,
    DopplerStrategy strategy = DopplerStrategy.Full,
    double receiveOffsetKHz = 0,
    double transmitOffsetKHz = 0) =>
    new()
    {
      TrackState = new SatelliteTrackState
      {
        Name = "RS-44",
        NoradId = "44909",
        Subpoint = new GeoCoordinate(0, 0),
        LookAngles = new LookAngles(180, 25, 800, rangeRateKmPerSec)
      },
      Mode = SsbMode,
      ReceiveOffsetKHz = receiveOffsetKHz,
      TransmitOffsetKHz = transmitOffsetKHz,
      DopplerStrategy = strategy,
      Corrected = DopplerFrequencyCalculator.Compute(
        SsbMode, rangeRateKmPerSec, receiveOffsetKHz, transmitOffsetKHz, strategy: strategy)
    };

  private static long ToHz(double kHz) => (long)(kHz * 1000.0);
}